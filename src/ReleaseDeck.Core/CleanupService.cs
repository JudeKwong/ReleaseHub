using System.Runtime.InteropServices;

namespace ReleaseDeck.Core;

public sealed class CleanupCandidate
{
    public string AbsolutePath { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset LastWriteUtc { get; set; }
    public string Sha256 { get; set; } = "";
    public bool IsOwnedByRun { get; set; }
    public bool IsRemoteVerified { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class CleanupPlan
{
    public string ReleaseDirectory { get; set; } = "";
    public bool PolicyConfigured { get; set; }
    public string? Note { get; set; }
    public List<string> KeepPatterns { get; set; } = new();
    public List<CleanupCandidate> Candidates { get; set; } = new();
    public int PreExistingNotOffered { get; set; }
    public List<string> Warnings { get; set; } = new();
}

public enum CleanupItemOutcome
{
    Cleaned,
    SkippedChanged,
    SkippedLocked,
    SkippedUnsafe,
    Failed,
}

public sealed class CleanupItemResult
{
    public string RelativePath { get; set; } = "";
    public CleanupItemOutcome Outcome { get; set; }
    public string Message { get; set; } = "";
}

public sealed class CleanupDisposalResult
{
    public List<CleanupItemResult> Items { get; set; } = new();
    public int Cleaned => Items.Count(i => i.Outcome == CleanupItemOutcome.Cleaned);
    public int NeedsAttention => Items.Count(i => i.Outcome != CleanupItemOutcome.Cleaned);
    public bool Success => NeedsAttention == 0;
}

public interface IFileDisposer
{
    /// <summary>Move one file out of the release directory. Implementations must not force-delete on failure.</summary>
    void DisposeFile(string path);
}

public sealed class FileDisposalException : IOException
{
    public FileDisposalException(string message, int nativeCode) : base(message)
    {
        NativeCode = nativeCode;
        HResult = unchecked((int)0x80070000) | nativeCode;
    }

    public int NativeCode { get; }
    public bool IsLocked => NativeCode is 0x20 or 0x21 or 0x7C;
}

public sealed class RecycleBinDisposer : IFileDisposer
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT fileOperation);

    public void DisposeFile(string path)
    {
        if (path.Length >= 32760)
            throw new FileDisposalException("路径过长，无法移入回收站；文件未被改动。", 0xCE);
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileDisposalException("文件已不存在。", 2);
        var from = Marshal.StringToHGlobalUni(full + "\0");
        try
        {
            var operation = new SHFILEOPSTRUCT
            {
                hwnd = IntPtr.Zero,
                wFunc = FO_DELETE,
                pFrom = from,
                pTo = IntPtr.Zero,
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
                fAnyOperationsAborted = false,
                hNameMappings = IntPtr.Zero,
                lpszProgressTitle = IntPtr.Zero,
            };
            var code = SHFileOperationW(ref operation);
            if (code != 0 || operation.fAnyOperationsAborted)
                throw new FileDisposalException($"移入回收站失败（系统代码 0x{code:X}）；未改用强制删除。", code);
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }
}

public sealed class CleanupService
{
    private readonly IFileDisposer _disposer;

    public CleanupService(IFileDisposer? disposer = null)
    {
        _disposer = disposer ?? new RecycleBinDisposer();
    }

    public async Task<CleanupPlan> BuildPlanAsync(
        ProjectRecord project,
        ProjectPolicy policy,
        ReleaseVersion version,
        Dictionary<string, FileStamp> beforeBuild,
        bool remoteVerified,
        CancellationToken cancellationToken = default)
    {
        if (!version.IsPrerelease && !remoteVerified)
            throw new InvalidOperationException("正式版在远端资产核对通过前，禁止生成清理候选。");

        var releaseRoot = PathUtil.NormalizeDirectory(Path.Combine(project.ProjectRoot, string.IsNullOrWhiteSpace(policy.ReleaseFolder) ? project.ReleaseFolder : policy.ReleaseFolder));
        var releaseDir = PathUtil.NormalizeDirectory(Path.Combine(releaseRoot, version.ToString()));
        var plan = new CleanupPlan
        {
            ReleaseDirectory = releaseDir,
            PolicyConfigured = policy.HasCleanupPolicy,
        };
        if (!policy.HasCleanupPolicy)
        {
            plan.Note = "未配置 LocalKeep，ReleaseDeck 不会判定冗余，也不会生成清理候选。";
            return plan;
        }
        if (!Directory.Exists(releaseDir))
        {
            plan.Note = "当前版本目录不存在，没有清理候选。";
            return plan;
        }
        var patterns = GlobSet.ExpandVersion(policy.LocalKeep, version);
        plan.KeepPatterns = patterns;
        var files = SafeFileWalker.EnumerateFiles(releaseDir, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = PathUtil.RelativePath(releaseDir, file);
            if (GlobSet.IsMatch(patterns, relative))
                continue;
            var owned = ReleaseSnapshot.WasCreatedOrChanged(beforeBuild, releaseDir, file);
            if (!remoteVerified && !owned)
            {
                plan.PreExistingNotOffered++;
                continue;
            }
            FileInfo info;
            try
            {
                info = new FileInfo(file);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
            }
            catch { continue; }
            string hash;
            try { hash = await FileHash.Sha256Async(file, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                plan.Warnings.Add($"{relative}：无法读取以计算校验值（{ex.Message}），未加入候选。");
                continue;
            }
            plan.Candidates.Add(new CleanupCandidate
            {
                AbsolutePath = PathUtil.NormalizeFile(file),
                RelativePath = relative,
                Size = info.Length,
                LastWriteUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                Sha256 = hash,
                IsOwnedByRun = owned,
                IsRemoteVerified = remoteVerified,
                Reason = remoteVerified
                    ? (owned ? "本次运行产生；远端已核对；不在 LocalKeep" : "远端已核对；不在 LocalKeep")
                    : "本次运行产生；不在 LocalKeep；Beta 无远端副本",
            });
        }
        if (plan.PreExistingNotOffered > 0)
        {
            plan.Warnings.Add($"Beta 仅本地保存：{plan.PreExistingNotOffered} 个非本次运行产生的冗余文件未加入清理候选（它们没有可核对的远端副本）。");
        }
        if (plan.Candidates.Count == 0 && plan.Warnings.Count == 0)
            plan.Note = "没有需要清理的冗余：本地文件均符合 LocalKeep。";
        return plan;
    }

    public async Task<CleanupDisposalResult> DisposeAsync(
        CleanupPlan plan,
        IEnumerable<CleanupCandidate> selected,
        CancellationToken cancellationToken = default)
    {
        var result = new CleanupDisposalResult();
        if (!Directory.Exists(plan.ReleaseDirectory))
            return result;
        var releaseRoot = PathUtil.NormalizeDirectory(plan.ReleaseDirectory);
        foreach (var candidate in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = new CleanupItemResult { RelativePath = candidate.RelativePath };
            result.Items.Add(item);
            string full;
            try { full = PathUtil.NormalizeFile(candidate.AbsolutePath); }
            catch (Exception ex)
            {
                item.Outcome = CleanupItemOutcome.SkippedUnsafe;
                item.Message = "路径无效：" + ex.Message;
                continue;
            }
            if (!PathUtil.IsInsideDirectory(full, releaseRoot) || !File.Exists(full))
            {
                item.Outcome = CleanupItemOutcome.SkippedUnsafe;
                item.Message = "文件不在本次版本目录内或已不存在，未处理。";
                continue;
            }
            var relative = PathUtil.RelativePath(releaseRoot, full);
            if (!relative.Equals(candidate.RelativePath, StringComparison.OrdinalIgnoreCase) ||
                GlobSet.IsMatch(plan.KeepPatterns, relative))
            {
                item.Outcome = CleanupItemOutcome.SkippedUnsafe;
                item.Message = "路径与预览不一致，或文件现在已匹配 LocalKeep；未处理。";
                continue;
            }
            try
            {
                var info = new FileInfo(full);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    item.Outcome = CleanupItemOutcome.SkippedUnsafe;
                    item.Message = "候选是符号链接/联接点，未跟随、未删除。";
                    continue;
                }
                if (info.Length != candidate.Size)
                {
                    item.Outcome = CleanupItemOutcome.SkippedChanged;
                    item.Message = "文件在预览后大小发生变化，未处理；请重新生成清理预览。";
                    continue;
                }
                var currentHash = await FileHash.Sha256Async(full, cancellationToken).ConfigureAwait(false);
                if (!currentHash.Equals(candidate.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    item.Outcome = CleanupItemOutcome.SkippedChanged;
                    item.Message = "文件内容在预览后发生变化，未处理；请重新生成清理预览。";
                    continue;
                }
                _disposer.DisposeFile(full);
                item.Outcome = CleanupItemOutcome.Cleaned;
                item.Message = "已移入回收站。";
            }
            catch (FileDisposalException ex)
            {
                if (ex.IsLocked)
                {
                    item.Outcome = CleanupItemOutcome.SkippedLocked;
                    item.Message = "文件被占用。未强制删除、未结束任何进程；请关闭占用程序后重试，或手动改名保留。";
                }
                else
                {
                    item.Outcome = CleanupItemOutcome.Failed;
                    item.Message = ex.Message;
                }
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
            {
                item.Outcome = CleanupItemOutcome.SkippedLocked;
                item.Message = "文件被占用。未强制删除、未结束任何进程；请关闭占用程序后重试，或手动改名保留。";
            }
            catch (UnauthorizedAccessException ex)
            {
                item.Outcome = CleanupItemOutcome.Failed;
                item.Message = "访问被拒绝或文件只读：" + ex.Message;
            }
            catch (Exception ex)
            {
                item.Outcome = CleanupItemOutcome.Failed;
                item.Message = "未处理：" + ex.Message;
            }
        }
        return result;
    }
}
