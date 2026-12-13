// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// The resx source generator emits SR in the global namespace with one Format method per resource;
// the lifted sources call SR.Format(resourceFormat, args).
internal static partial class SR
{
    internal static string Format(string resourceFormat, params object?[] args) =>
        string.Format(Culture, resourceFormat, args);
}
