// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 UnityAssetExplorer contributors

namespace UnityAssetExplorer.Native.Formats.Oodle;

/// <summary>Deployment location for the audited, bundled Ooz binary; constructing options never loads it.</summary>
public sealed record OozOptions
{
    /// <summary>
    /// An explicit, fully qualified local file path. Network paths and DLL search-path probing are not supported.
    /// The binary must match the version and SHA-256 documented in licenses/Ooz/OozCorrespondingSource.zip.
    /// </summary>
    public string LibraryPath { get; init; } =
        Path.Combine(AppContext.BaseDirectory, "native", "win-x64", "AnimeStudio.Ooz.dll");
}
