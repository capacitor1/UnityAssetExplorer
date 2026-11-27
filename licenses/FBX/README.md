# FBX Native

- File: `win-x64/AnimeStudio.FBXNative.dll`
- Size: 4,653,056 bytes; AMD64 PE32+.
- SHA-256: `E2D34781E397370E86B46C1000678E61319AA8B4C0C9CA3DC83C6F38174E26D0`.
- Source: AnimeStudio `AnimeStudio.Libraries/AnimeStudio.FBXNative.dll` (reference checkout).
- Wrapper/native adapter: AnimeStudio (MIT). The DLL statically includes Autodesk FBX SDK 2020.3.7.
- AnimeStudio FBX SDK binary is distributed under Autodesk's FBX SDK terms. The repository does not
  ship a separate Autodesk license text with this copy; a release publisher must verify and include
  the applicable Autodesk terms before redistribution. If redistribution is not permitted, remove
  the DLL; the app then reports a clear unavailable message and GLB/OBJ continue to work.
- Runtime use: binary FBX export only. The managed adapter checks the fixed length/SHA-256, loads
  through an explicit path, and never probes PATH or a game installation. ASCII FBX is not exposed.
