# Third-Party Notices — Cut-Sheet PDF Reporting

This directory contains bundled assets and attribution notices for `CuttingOptimizer.Infrastructure.Reporting`.

## Bundled Fonts

### IBM Plex Sans (`@ibm/plex-sans@1.3.6`)
- **Files:** `IBMPlexSans-Regular.ttf`, `IBMPlexSans-Bold.ttf`
- **Source:** Official GitHub release `IBM/plex` tag `@ibm/plex-sans@1.3.6` (`ibm-plex-sans.zip`, `fonts/complete/ttf/`)
- **License:** SIL Open Font License, Version 1.1 (full text in `OFL-1.1.txt`)
- **SHA-256:**
  - `IBMPlexSans-Regular.ttf`: `B47EBD72B5CE53B60F909033FF84D6FC12358CC147E2981F8C321AD3F36246B6`
  - `IBMPlexSans-Bold.ttf`: `22F59D358E8B9B9FB38AC6EE26A7EA7263FFA1C89A9056C101ACFF5ADD91F5D6`
  - `OFL-1.1.txt`: `7E6B2818EDBD8F6A01AE80641CC8F16A51080D08FB4E532BE3A0B6F74ADB07DA`
- **Glyph coverage:** Extended Latin, Cyrillic, and Greek. Characters outside the bundled font glyph tables cause an explicit `CutSheetRenderingException` naming the unsupported Unicode code point(s); host system fonts are never used as fallbacks.

## Rendering Dependencies (NuGet)

- **`SkiaSharp` `4.159.0`** — MIT License (verified from NuGet `.nuspec` metadata).
- **`SkiaSharp.NativeAssets.Linux.NoDependencies` `4.159.0`** — MIT License (verified from NuGet `.nuspec` metadata; avoids external `libfontconfig1` requirement on Linux).
- **`PdfPig` `0.1.16`** (test-only in `CuttingOptimizer.IntegrationTests`) — Apache License 2.0 (verified from NuGet `.nuspec` metadata).
