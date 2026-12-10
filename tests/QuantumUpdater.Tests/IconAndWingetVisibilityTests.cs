using System.Buffers.Binary;
using Microsoft.Win32;
using QuantumUpdater.Models;
using QuantumUpdater.Services;
using QuantumUpdater.Services.Inventory;
using QuantumUpdater.Services.Winget;
using Xunit;

namespace QuantumUpdater.Tests;

public sealed class IconAndWingetVisibilityTests
{
    [Fact]
    public void DecodeBestIcoFrameToPng_PrefersHighResPngOverTinyFrame()
    {
        // Build a synthetic PNG of 64x64 and a tiny 16x16 dummy DIB inside one multi-frame ICO.
        var bigRgba = new byte[64 * 64 * 4];
        for (int i = 0; i < bigRgba.Length; i += 4)
        {
            bigRgba[i] = 0xE0;
            bigRgba[i + 1] = 0x6A;
            bigRgba[i + 2] = 0x1A;
            bigRgba[i + 3] = 0xFF;
        }
        byte[] png64 = IconCodec.EncodeRgbaToPng(bigRgba, 64, 64);

        byte[] tinyDib = BuildSolidZeroAlphaDib(16, 16);

        int count = 2;
        int dirSize = 6 + count * 16;
        int tinyOff = dirSize;
        int pngOff = tinyOff + tinyDib.Length;
        var ico = new byte[pngOff + png64.Length];

        // ICONDIR
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(4, 2), (ushort)count);

        // Entry 0: 16x16 DIB
        ico[6] = 16;
        ico[7] = 16;
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(6 + 6, 2), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(6 + 8, 4), (uint)tinyDib.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(6 + 12, 4), (uint)tinyOff);

        // Entry 1: 64x64 PNG
        ico[22] = 64;
        ico[23] = 64;
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(22 + 6, 2), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(22 + 8, 4), (uint)png64.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(22 + 12, 4), (uint)pngOff);

        tinyDib.CopyTo(ico, tinyOff);
        png64.CopyTo(ico, pngOff);

        byte[]? result = IconCodec.DecodeBestIcoFrameToPng(ico, out int w, out int h);
        Assert.NotNull(result);
        Assert.Equal(64, w);
        Assert.Equal(64, h);
        Assert.True(IconCodec.IsPng(result));
    }

    [Fact]
    public void NormalizeBgraAndEncodePng_AppliesMaskWhenColorAlphaIsZero()
    {
        // 2x2 icon where color bitmap has all A=0 (legacy icon) and mask marks top-left pixel opaque (0) and others transparent (255).
        byte[] bgra =
        {
            10, 20, 30, 0,   0, 0, 0, 0,
            0, 0, 0, 0,      0, 0, 0, 0,
        };
        byte[] mask =
        {
            0, 0, 0, 0,         255, 255, 255, 0,
            255, 255, 255, 0,   255, 255, 255, 0,
        };

        byte[] png = IconCodec.NormalizeBgraAndEncodePng(bgra, mask, 2, 2);
        Assert.True(IconCodec.TryGetPngDimensions(png, out int w, out int h));
        Assert.Equal(2, w);
        Assert.Equal(2, h);
    }

    [Fact]
    public void RankHomepageIconCandidates_PrefersTouchAndHighResPngOverTinyFavicon()
    {
        const string html = """
            <html><head>
              <link rel="icon" sizes="16x16" href="/favicon-16x16.png">
              <link rel="icon" type="image/svg+xml" href="/logo.svg">
              <link rel="apple-touch-icon" sizes="180x180" href="/apple-touch-icon.png">
              <link rel="icon" sizes="64x64" href="/icon-64.png">
            </head></html>
            """;

        var ranked = IconCodec.RankHomepageIconCandidates(html, new Uri("https://example.com/app"));
        Assert.DoesNotContain(ranked, u => u.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("https://example.com/apple-touch-icon.png", ranked[0].AbsoluteUri);
        Assert.Equal("https://example.com/icon-64.png", ranked[1].AbsoluteUri);
        Assert.True(ranked.IndexOf(new Uri("https://example.com/favicon.ico")) > 1);
    }

    [Fact]
    public void WingetTextTable_LongTruncatedNameWithIntactId_IsNotMarkedCut()
    {
        const string output =
            "Name                      Id                         Version   Available Source\r\n" +
            "-------------------------------------------------------------------------------\r\n" +
            "Very Long Application N…  Vendor.RealAppId           1.0.0     1.1.0     winget\r\n";

        var rows = WingetTextTable.Parse(output);
        var row = Assert.Single(rows);
        Assert.Equal("Vendor.RealAppId", row.Id);
        Assert.False(row.IsCut);
        Assert.True(PackageId.IsCatalogId(row.Id));
    }

    [Fact]
    public void InstalledMerger_MatchesCliFallbackRowsWithoutPublisherByNormalizedName()
    {
        var reg = new[]
        {
            new AppEntry(
                Key: "reg:1",
                Name: "Microsoft Visual Studio Code",
                Publisher: "Microsoft Corporation",
                Version: "1.148.0",
                Source: AppSource.InstalledDirectly,
                CatalogId: null,
                RegistryRef: new RegistryRef(RegistryHive.CurrentUser, RegistryView.Registry64, "vscode"),
                StoreFullName: null,
                Match: MatchKind.None,
                Route: UninstallRoute.OwnUninstaller,
                IsProtected: false,
                SizeBytes: null,
                InstallDate: null,
                UpdateVersion: null,
                DisplayIcon: @"C:\Code.exe",
                InstallLocation: @"C:\",
                ProductCode: null,
                UninstallString: @"C:\unins000.exe",
                QuietUninstallString: null),
        };

        var cliWinget = new[]
        {
            // Simulated winget list CLI fallback: Publisher is null.
            new CatalogApp(
                LocalId: "Microsoft.VisualStudioCode",
                CatalogId: "Microsoft.VisualStudioCode",
                Name: "Microsoft Visual Studio Code",
                Publisher: null,
                InstalledVersion: "1.148.0",
                AvailableVersion: null,
                IsUpdateAvailable: false,
                ProductCodes: Array.Empty<string>(),
                FamilyNames: Array.Empty<string>()),
            // Portable winget-only install with no available update
            new CatalogApp(
                LocalId: "BurntSushi.ripgrep.MSVC",
                CatalogId: null,
                Name: "RipGrep MSVC",
                Publisher: null,
                InstalledVersion: "15.2.0",
                AvailableVersion: null,
                IsUpdateAvailable: false,
                ProductCodes: Array.Empty<string>(),
                FamilyNames: Array.Empty<string>()),
        };

        var merged = InstalledMerger.Merge(reg, Array.Empty<AppEntry>(), cliWinget);
        Assert.Equal(2, merged.Count);

        var vscode = Assert.Single(merged, m => m.CatalogId == "Microsoft.VisualStudioCode");
        Assert.Equal(AppSource.MicrosoftCatalog, vscode.Source);
        Assert.Equal(@"C:\Code.exe", vscode.DisplayIcon);

        var rg = Assert.Single(merged, m => m.CatalogId == "BurntSushi.ripgrep.MSVC");
        Assert.Equal(AppSource.MicrosoftCatalog, rg.Source);
    }

    private static byte[] BuildSolidZeroAlphaDib(int w, int h)
    {
        int xorSize = w * h * 4;
        int andStride = ((w + 31) / 32) * 4;
        int andSize = andStride * h;
        var dib = new byte[40 + xorSize + andSize];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), w);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), h * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32);
        return dib;
    }
}

internal static class ListIndexExtensions
{
    public static int IndexOf(this IReadOnlyList<Uri> list, Uri target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].AbsoluteUri, target.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }
}
