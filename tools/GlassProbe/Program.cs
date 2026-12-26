using LiquidGlass;

var (hash, ok) = GlassSelfTest.Verify();
Console.WriteLine("LiquidGlass golden hash: " + hash);
Console.WriteLine("expected:                " + GlassSelfTest.ExpectedHash);
Console.WriteLine(ok ? "GLASS SELFTEST OK" : "GLASS SELFTEST FAILED");
return ok ? 0 : 1;
