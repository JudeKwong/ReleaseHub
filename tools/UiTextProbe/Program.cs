using System.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: UiTextProbe <png> [png...]");
    return 1;
}

var engine = OcrEngine.TryCreateFromUserProfileLanguages();
if (engine is null)
{
    Console.Error.WriteLine("No OCR engine available from user profile languages.");
    return 2;
}

foreach (var path in args)
{
    Console.WriteLine("=== " + Path.GetFileName(path) + " ===");
    var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
    using var stream = await file.OpenAsync(FileAccessMode.Read);
    var decoder = await BitmapDecoder.CreateAsync(stream);
    using var bitmap = await decoder.GetSoftwareBitmapAsync();
    var result = await engine.RecognizeAsync(bitmap);
    foreach (var line in result.Lines.OrderBy(l => l.Words.Min(w => w.BoundingRect.Top)).ThenBy(l => l.Words.Min(w => w.BoundingRect.Left)))
    {
        var left = line.Words.Min(w => w.BoundingRect.Left);
        var top = line.Words.Min(w => w.BoundingRect.Top);
        var right = line.Words.Max(w => w.BoundingRect.Left + w.BoundingRect.Width);
        var bottom = line.Words.Max(w => w.BoundingRect.Top + w.BoundingRect.Height);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{left,5:0},{top,5:0} - {right,5:0},{bottom,5:0}] {line.Text}"));
    }
}
return 0;
