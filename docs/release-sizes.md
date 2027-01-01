# Release sizes

The size of each release's Windows zip (MFC-861, E19-S01). `tools/publish-release/New-Release.ps1` prints the numbers and a breakdown by native library at the end of the build, writes them to `artifacts/release/<version>/size-report.md`, adds them to the release notes ("Download size"), and warns when the zip grew more than 10% over the last row of the table below. After a release, add its row here (the script prints it).

| Version | Zip (MB) | Unpacked (MB) | What changed |
|---|---:|---:|---|
| 1.5.0 | 93.4 | 228 | Self-contained, no ReadyToRun (measured on the 1.5.0 build settings, MFC-161). |
| 1.6.0 | 127.3 | 307.7 | ReadyToRun on (MFC-857): start-up about 25% faster (1.5 s to 1.1 s to the main window). The zip is now Velopack's (the app under `current\`); the new Setup.exe is 134.4 MB. Measured by the release workflow (zip +36% over 1.5.0). |
| 1.7.0 | 130.7 | 314.9 | Setup.exe 137.9 MB. Measured by the release workflow. |
| 1.8.0 | 131.9 | 317.9 | Setup.exe 139.1 MB, delta update 7.0 MB. Measured by the release workflow. |
| 1.9.0 | 133.7 | 322.3 | Setup.exe 140.9 MB, delta update 9.0 MB. Measured by the release workflow. |
| 1.10.0 | 135.7 | 327.2 | Setup.exe 142.8 MB, delta update 9.8 MB. Measured by the release workflow. |
| 1.11.0 | 136.8 | 329.6 | Setup.exe 144.0 MB, delta update 10.1 MB. Measured by the release workflow. |

Where the 1.6.0 size goes (unpacked, MB): managed assemblies 203.6 (of which `Microsoft.Windows.SDK.NET.dll` alone is 57), LibVLC 34.6, SkiaSharp/HarfBuzz/ANGLE 18.0, DirectML 17.7, ONNX Runtime 16.5, .NET runtime 13.2, SQLite 1.9.
