// Copyright Tentacle. All Rights Reserved.
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Tcl
{
    /// <summary>
    /// Puts the Tentacle core's license files beside its library in every Windows
    /// and Linux player build: the core's own license and the notices of the third-party code
    /// compiled into it, which have to go with every copy of the library, the one
    /// inside a shipped game included.
    ///
    /// Unity copies the library into the player's <c>&lt;Game&gt;_Data/Plugins</c>
    /// folder but leaves out the text files beside it in the package, so this copies
    /// each one the package holds next to every copy of the library the build made.
    /// A build without the library (the package installed without its native
    /// plugin) gets nothing.
    /// </summary>
    internal sealed class CoreLicenseBuildStep : IPostprocessBuildWithReport
    {
        /// <summary>
        /// The core's library on each platform it is built for, as the package and a
        /// player build name it: Windows's, then Linux's.
        /// </summary>
        internal static readonly string[] LibraryFileNames =
        {
            "tentacle_ffi.dll",
            "libtentacle_ffi.so",
        };

        /// <summary>The license files the package keeps beside the library.</summary>
        internal static readonly string[] LicenseFileNames =
        {
            "TENTACLE-CORE-LICENSE.md",
            "THIRD-PARTY-NOTICES.txt",
        };

        /// <inheritdoc />
        public int callbackOrder => 0;

        /// <inheritdoc />
        public void OnPostprocessBuild(BuildReport report)
        {
            if (!AppliesTo(report.summary.platform)) return;

            var source = PackageLibraryFolder();
            if (source == null) return;

            CopyBesideBuiltLibrary(source, report.summary.outputPath);
        }

        /// <summary>
        /// Whether a build for the target can carry the library: it is set up for
        /// 64-bit Windows and Linux players alone.
        /// </summary>
        internal static bool AppliesTo(BuildTarget target)
        {
            return target == BuildTarget.StandaloneWindows64 || target == BuildTarget.StandaloneLinux64;
        }

        /// <summary>
        /// The package folder holding the library and its license files, or null when
        /// the package cannot be found.
        /// </summary>
        internal static string PackageLibraryFolder()
        {
            var package = PackageInfo.FindForAssembly(typeof(CoreLicenseBuildStep).Assembly);
            if (package == null) return null;
            return Path.Combine(package.resolvedPath, "Runtime", "Plugins", "x86_64");
        }

        /// <summary>
        /// Copies each license file in <paramref name="sourceFolder"/> beside every
        /// copy of the library under the Plugins folder of the player at
        /// <paramref name="playerPath"/> (its executable), and returns the files it
        /// wrote. Warns about a license file the package lacks when the build did
        /// carry the library.
        /// </summary>
        internal static List<string> CopyBesideBuiltLibrary(string sourceFolder, string playerPath)
        {
            var written = new List<string>();
            var dataFolder = Path.Combine(
                Path.GetDirectoryName(playerPath) ?? "",
                Path.GetFileNameWithoutExtension(playerPath) + "_Data");
            var pluginsFolder = Path.Combine(dataFolder, "Plugins");
            if (!Directory.Exists(pluginsFolder)) return written;

            var libraries = new List<string>();
            foreach (var libraryName in LibraryFileNames)
            {
                libraries.AddRange(Directory.GetFiles(pluginsFolder, libraryName, SearchOption.AllDirectories));
            }
            foreach (var library in libraries)
            {
                var targetFolder = Path.GetDirectoryName(library) ?? pluginsFolder;
                foreach (var name in LicenseFileNames)
                {
                    var source = Path.Combine(sourceFolder, name);
                    if (!File.Exists(source))
                    {
                        Debug.LogWarning(
                            "[Tentacle] " + name + " is missing from " + sourceFolder
                            + ", so the build carries Tentacle's core without it. Reinstall the Tentacle package.");
                        continue;
                    }
                    var target = Path.Combine(targetFolder, name);
                    File.Copy(source, target, true);
                    written.Add(target);
                }
            }
            return written;
        }
    }
}
