# Release sizes

The size of each release's Windows zip (MFC-861, E19-S01). `tools/publish-release/New-Release.ps1` prints the numbers and a breakdown by native library at the end of the build, writes them to `artifacts/release/<version>/size-report.md`, adds them to the release notes ("Download size"), and warns when the zip grew more than 10% over the last row of the table below. After a release, add its row here (the script prints it).

| Version | Zip (MB) | Unpacked (MB) | What changed |
|---|---:|---:|---|
| 1.5.0 | 93.4 | 228 | Self-contained, no ReadyToRun (measured on the 1.5.0 build settings, MFC-161). |
| 1.6.0 | 124.1 | 305.7 | ReadyToRun on (MFC-857): start-up about 25% faster (1.5 s to 1.1 s to the main window), +31 MB zip, +78 MB unpacked. |

Where the 1.6.0 size goes (unpacked, MB): managed assemblies 203.6 (of which `Microsoft.Windows.SDK.NET.dll` alone is 57), LibVLC 34.6, SkiaSharp/HarfBuzz/ANGLE 18.0, DirectML 17.7, ONNX Runtime 16.5, .NET runtime 13.2, SQLite 1.9.
