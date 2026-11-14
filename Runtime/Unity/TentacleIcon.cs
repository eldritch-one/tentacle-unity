// Copyright Tentacle. All Rights Reserved.

namespace Tcl
{
    // The texture is the logo with every size an editor draws a component icon
    // at made ahead of time (plugins/icons/make_icons.py), so Unity picks a size
    // made for it rather than shrinking the logo itself. Unity reads the
    // [Icon] attribute from 2021.2; older editors keep their default icons.
    /// <summary>
    /// The icon every Tentacle component and asset shows in the Editor.
    /// </summary>
    internal static class TentacleIcon
    {
        /// <summary>Where the icon's texture is, as the [Icon] attribute takes it.</summary>
        internal const string Path = "Packages/com.eldritchone.tentacle/Editor/Icons/Tentacle Icon.asset";
    }
}
