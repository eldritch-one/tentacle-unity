// Copyright Tentacle. All Rights Reserved.
using System;
using System.Runtime.InteropServices;

namespace Tcl
{
    // The C ABI of the Tentacle core (crates/tentacle-ffi, declared in
    // include/tentacle_ffi.h), one to one. Blittable types only - IntPtr
    // handles, byte arrays, and integers - so Mono and IL2CPP marshal it
    // identically, and there are no callbacks: IL2CPP would need every one to be
    // a static method, and a domain reload would leave one dangling.
    //
    // A WebGL player has no native library: the same functions come from the
    // package's TentacleCore.jslib, which runs them over the core built for web
    // pages (the tentacle-core-browser build the player carries in
    // StreamingAssets/TentacleCore), so everything above this class is the same
    // on every platform. There the poll answers a 32-bit length, since a 64-bit
    // integer returned from JavaScript would need Emscripten's legalization, and
    // three calls only a page has follow the C ABI's.
    /// <summary>The native Tentacle core's functions.</summary>
    internal static class TentacleCoreNative
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        /// <summary>The functions the package's TentacleCore.jslib links into the player.</summary>
        private const string Library = "__Internal";

        /// <summary>Whether the core is the one built for web pages, in a WebGL player.</summary>
        internal static readonly bool InBrowser = true;
#else
        /// <summary>The library's name, which Unity resolves per platform (tentacle_ffi.dll on Windows, libtentacle_ffi.so on Linux, libtentacle_ffi.dylib on macOS).</summary>
        private const string Library = "tentacle_ffi";

        /// <summary>Whether the core is the one built for web pages, in a WebGL player.</summary>
        internal static readonly bool InBrowser = false;
#endif

        /// <summary>tcl_connection_send's success result.</summary>
        internal const int Ok = 0;

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr tcl_version();

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr tcl_core_create(byte[] configJson, UIntPtr length);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tcl_core_destroy(IntPtr core);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr tcl_connection_open(IntPtr core);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int tcl_connection_send(IntPtr connection, byte[] frame, UIntPtr length);

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int tcl_connection_poll(IntPtr connection, byte[] buffer, UIntPtr capacity);
#else
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern long tcl_connection_poll(IntPtr connection, byte[] buffer, UIntPtr capacity);
#endif

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int tcl_connection_wait(IntPtr connection, uint timeoutMilliseconds);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int tcl_connection_is_closed(IntPtr connection);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tcl_connection_close(IntPtr connection);

#if UNITY_WEBGL && !UNITY_EDITOR
        /// <summary>
        /// Names the folder the core built for web pages loads from, as a URL
        /// (the player's StreamingAssets/TentacleCore/). Before tcl_core_create.
        /// </summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tcl_web_set_core_url(byte[] url, UIntPtr length);

        /// <summary>
        /// Why the core built for web pages could not load or start, as UTF-8
        /// written into <paramref name="buffer"/>: its length, minus the size
        /// needed when the buffer is too small, or zero when nothing went wrong.
        /// </summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int tcl_web_problem(byte[] buffer, UIntPtr capacity);

        /// <summary>
        /// Opens <paramref name="url"/> in a new tab. A browser that blocks it,
        /// because no click led to it, has it opened on the player's next click
        /// or key press on the page instead.
        /// </summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tcl_web_open_url(byte[] url, UIntPtr length);
#endif
    }
}
