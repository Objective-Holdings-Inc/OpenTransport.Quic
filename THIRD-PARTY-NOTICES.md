# Third-party notices

OpenTransport.Quic is MIT-licensed (see `LICENSE`). It contains code and binaries from the
projects below. Every lifted source file keeps its original header and is listed in the table of
its project with the upstream path and commit it was taken from. `LicenseTests` fails the build
when a file with an upstream header is missing from this file.

This is a skeleton: the tables are filled in by the slices that add the code (see
`docs/design/slice-plan.md`).

## dotnet/runtime

- Project: <https://github.com/dotnet/runtime>
- Licence: MIT
- Copyright: Copyright (c) .NET Foundation and Contributors
- Base: tag `v11.0.0`, commit `deae2e32bf0e018e09d64597b7c59b62b73bb3ce`, plus the cherry-picks
  listed per file.

| Our path | Upstream path | Upstream commit | Changes |
| --- | --- | --- | --- |
| `.editorconfig` | `.editorconfig` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Attribution comment at the top; repository additions in the last section |

Licence text:

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## microsoft/msquic

- Project: <https://github.com/microsoft/msquic>
- Licence: MIT
- Copyright: Copyright (c) Microsoft Corporation
- Used for: the C# interop files under `Interop/` (originally `src/cs/lib`, as carried by
  dotnet/runtime), and the native `libmsquic` binaries in `OpenTransport.Quic.Native`.
- Native base: tag `v2.6.4`, commit `4504c53564948c8075d6854a08c77e574c5cd3f9`.

| Our path or asset | Upstream path | Upstream commit | Changes |
| --- | --- | --- | --- |
| (none yet) | | | |

Licence text:

```text
Copyright (c) Microsoft Corporation.

MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED *AS IS*, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## quictls (OpenSSL fork), statically linked into the macOS `libmsquic.dylib`

- Project: <https://github.com/quictls/openssl>
- Licence: Apache License 2.0 (`LICENSE.txt` at the pinned commit begins "Apache License, Version
  2.0, January 2004")
- Pinned commit: `ff36838bb69801cad56823159a036977bcbe5c75` (the msquic `v2.6.4` submodule)
- The full Apache-2.0 text and any `NOTICE` content from that commit are copied here by slice N1.
