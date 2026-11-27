AnimeStudio.ACL.ZZZV2.dll — build and source retention
=======================================================

The shipped binary was built from the vendored source in `ZzzV2Source.zip`
(`AnimeStudio.ACL.ZZZV2`, MIT, with the vendored ACL and Realtime Math trees).
The source is retained unchanged; the build uses a MinGW-w64 GCC 15.2 x86_64
toolchain available on the build machine.

Command line used:

  g++ -std=c++20 -O2 -shared -DAS_DLL -DACLZZZV2_EXPORTS -DWIN32 -DNDEBUG -I. \
      ACLLibrary.cpp dllmain.cpp \
      -o AnimeStudio.ACL.ZZZV2.dll \
      -static-libgcc -static-libstdc++ -Wl,--no-insert-timestamp

The MinGW runtime `libwinpthread-1.dll` is distributed beside the DLL under
`native/win-x64/`; its license and runtime exception are in
`licenses/acl/winpthreads/`.

`AnimeStudio.ACL.ZZZV2.dll` is used only by the explicitly selected
`hoyo.zzz` plugin through the isolated single-request ACL console worker. It is
not loaded by a game, is not borrowed from a game installation, and is not a
game DLL. The DLL SHA-256 is checked by `AclZzzLibrary.ValidateIdentity`.
