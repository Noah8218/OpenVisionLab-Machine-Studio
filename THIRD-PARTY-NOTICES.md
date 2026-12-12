# Third-Party Notices

OpenVisionLab Machine Studio's framework-dependent Windows publish distributes
the following third-party assemblies.

## WPF-UI 4.3.0 and WPF-UI.Abstractions 4.3.0

- Project: https://github.com/lepoco/wpfui
- License: MIT
- Copyright (c) 2021-2025 Leszek Pomianowski and WPF UI Contributors

The publish output includes the package's complete `LICENSE.md` and
`ThirdPartyNotices.txt` under `THIRD-PARTY-NOTICES`.

## Microsoft.Xaml.Behaviors.Wpf 1.1.122

- Project: https://github.com/microsoft/XamlBehaviorsWpf
- License: MIT
- Copyright (c) Microsoft Corporation. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## SharpGL.WPF 3.1.1 and SharpGL 3.1.1

- Project: https://github.com/dwmkerr/sharpgl
- License: MIT
- Copyright (c) Dave Kerr

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## System.Drawing.Common 8.0.27

- Project: https://github.com/dotnet/winforms
- License: MIT
- Copyright (c) Microsoft Corporation. All rights reserved.

Pinned explicitly because SharpGL.WPF 3.1.1 requests 4.7.0, which is not in the
offline package cache. The package's `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`
apply.

## Dirkster.AvalonDock 4.74.1

- Project: https://github.com/Dirkster99/AvalonDock
- License: Microsoft Public License (Ms-PL)
- Package copyright: 2017-2026, AvalonDock contributors

The unchanged package assembly supplies native document/tool docking, tabs,
floating windows and auto-hide. The package's complete license is distributed
as `THIRD-PARTY-NOTICES/AvalonDock-LICENSE.txt` in build and publish outputs.

## Pretendard 1.3.9 (font)

- Project: https://github.com/orioncactus/pretendard
- License: SIL Open Font License, Version 1.1
- Copyright (c) 2021, Kil Hyung-jin (https://github.com/orioncactus/pretendard),
  with Reserved Font Name Pretendard.

The unmodified static TrueType faces Regular, Medium, SemiBold and Bold are
embedded as resources in `OpenVisionLab.Wpf.Theme.dll` and are used as the
application's interface font; nothing is installed on the system. The complete
license text is distributed as `THIRD-PARTY-NOTICES/Pretendard-OFL.txt` in build
and publish outputs. The font is not sold on its own.

## Framework prerequisite

The application requires a compatible Microsoft .NET 8 Windows Desktop
Runtime. That runtime is not bundled in the framework-dependent archive.

## Adapted inspection images

Seven camera inputs use material licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
See [asset provenance](ASSET-PROVENANCE.json) for authors, source URLs, hashes and changes.

- cap — Tobias Schmieg and Manuel Schulz, Lithium-Ion-Cell 18650 Labeled Polarity-Aware Anomaly Dataset.
- carrier, chip, pcb and underside — Yang Zou, Jongheon Jeong, Latha Pemula, Dongqing Zhang and Onkar Dabeer, Visual Anomaly (VisA).
- housing and tray — Hodaň et al., T-LESS, WACV 2017.

The samples use crops, grayscale conversion and relative height normalization.
Visible markings belong to the source images and do not imply endorsement.
