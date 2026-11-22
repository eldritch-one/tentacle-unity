// Copyright Tentacle. All Rights Reserved.
using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Tcl
{
    /// <summary>
    /// Keeps the Tentacle core out of a player build that never runs it.
    ///
    /// Only Embedded mode runs the core, so a build whose
    /// <see cref="TentacleSettings.BuildMode"/> is Paired leaves the package's
    /// library (<c>tentacle_ffi.dll</c>, <c>libtentacle_ffi.so</c> on Linux, or <c>libtentacle_ffi.dylib</c> on macOS) out, and with it the license files
    /// <see cref="CoreLicenseBuildStep"/> puts beside it, unless
    /// <see cref="TentacleSettings.IncludeCoreInPairedBuilds"/> asks for it (to run the
    /// build with <c>-tentacle-mode embedded</c>). The Editor keeps loading it either
    /// way.
    /// </summary>
    // The library's import settings are the package's own, and a package installed
    // from a tarball cannot be written to, so rather than change them this hands the
    // library's importer a delegate the editor asks while it builds. The delegate is
    // not saved, so it is handed over again on every domain load and before every build.
    [InitializeOnLoad]
    internal static class CoreInBuilds
    {
        /// <summary>The core's library on each platform, as the package names it.</summary>
        internal static readonly string[] LibraryFileNames = CoreLicenseBuildStep.LibraryFileNames;

        /// <summary>The package's own folder, where its library is.</summary>
        private const string PackageFolder = "Packages/com.eldritchone.tentacle/";

        /// <summary>Where the settings come from, which the tests replace.</summary>
        internal static Func<TentacleSettings> SettingsSource = TentacleSettings.LoadOrDefault;

        static CoreInBuilds()
        {
            Install();
        }

        /// <summary>
        /// Whether a build ships the core: when its Build Mode,
        /// <paramref name="buildMode"/>, is Embedded, or when
        /// <paramref name="includeInPairedBuilds"/> asks for it in a Paired build too.
        /// </summary>
        internal static bool ShipsCore(TentacleMode buildMode, bool includeInPairedBuilds)
        {
            return buildMode == TentacleMode.Embedded || includeInPairedBuilds;
        }

        /// <summary>Whether a build ships the core, by the project's settings.</summary>
        internal static bool ShipsCore()
        {
            var settings = SettingsSource();
            return ShipsCore(settings.BuildMode, settings.IncludeCoreInPairedBuilds);
        }

        /// <summary>Whether <paramref name="assetPath"/> is the package's library, for any platform.</summary>
        internal static bool IsPackageLibrary(string assetPath)
        {
            if (assetPath == null || !assetPath.StartsWith(PackageFolder, StringComparison.Ordinal)) return false;
            foreach (var name in LibraryFileNames)
            {
                if (assetPath.EndsWith("/" + name, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Hands the package's library's importer the delegate that decides, as each
        /// build asks, whether the build carries it.
        /// </summary>
        internal static void Install()
        {
            foreach (var importer in PluginImporter.GetAllImporters())
            {
                if (IsPackageLibrary(importer.assetPath)) importer.SetIncludeInBuildDelegate(_ => ShipsCore());
            }
        }

        /// <summary>
        /// Hands the delegate over again as a build starts, for a library installed
        /// since the domain loaded.
        /// </summary>
        internal sealed class BeforeBuild : IPreprocessBuildWithReport
        {
            /// <inheritdoc />
            public int callbackOrder => 0;

            /// <inheritdoc />
            public void OnPreprocessBuild(BuildReport report)
            {
                Install();
            }
        }
    }
}
