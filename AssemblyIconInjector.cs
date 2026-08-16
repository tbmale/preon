using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Preon
{
    /// <summary>
    /// Injects a Windows Explorer-visible application icon as native PE resources
    /// (RT_ICON + RT_GROUP_ICON) into an executable. Windows only — the Win32
    /// <c>BeginUpdateResource</c>/<c>UpdateResource</c>/<c>EndUpdateResource</c> APIs
    /// are used, so a plain native PE (e.g. the .NET apphost) can be processed directly
    /// without going through Mono.Cecil.
    /// </summary>
    public static class AssemblyIconInjector
    {
        public const string MAINICON_NAME = "MAINICON";

        /// <summary>
        /// Creates <paramref name="outputExe"/> from <paramref name="peFile"/> with the
        /// icon from <paramref name="iconFile"/> injected as native PE resources.
        /// Works for any PE (managed or native apphost).
        /// </summary>
        public static void InjectIconIntoPe(string peFile, string iconFile, string outputExe)
        {
            if (string.IsNullOrEmpty(peFile)) throw new ArgumentNullException(nameof(peFile));
            if (string.IsNullOrEmpty(iconFile)) throw new ArgumentNullException(nameof(iconFile));
            if (string.IsNullOrEmpty(outputExe)) throw new ArgumentNullException(nameof(outputExe));
            if (!File.Exists(peFile)) throw new FileNotFoundException($"Input executable not found: {peFile}", peFile);
            if (!File.Exists(iconFile)) throw new FileNotFoundException($"Icon file not found: {iconFile}", iconFile);

            string tempExe = Path.Combine(Path.GetTempPath(), $"preon_icon_{Guid.NewGuid():N}.exe");
            File.Copy(peFile, tempExe, overwrite: true);

            try
            {
                InjectNativeIcon(tempExe, iconFile);
                CopyOrMoveFile(tempExe, outputExe);
            }
            finally
            {
                try { File.Delete(tempExe); } catch { /* best effort */ }
            }
        }

        /// <summary>
        /// Injects native RT_ICON and RT_GROUP_ICON resources into a PE file in-place.
        /// </summary>
        private static void InjectNativeIcon(string peFile, string iconFile)
        {
            IcoFile ico;
            try
            {
                ico = IcoParser.Parse(iconFile);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Failed to parse ICO file '{iconFile}'. Inner error: {ex.Message}", ex);
            }

            if (ico.Images == null || ico.Images.Count == 0)
                throw new InvalidDataException($"ICO file '{iconFile}' contains no icon images.");

            for (int i = 0; i < ico.Images.Count; i++)
                ico.Images[i].Id = i + 1;

            byte[] groupIconData = IcoParser.BuildGroupIconResource(ico);

            IntPtr hUpdate = NativeMethods.BeginUpdateResource(peFile, bDeleteExistingResources: false);
            if (hUpdate == IntPtr.Zero)
            {
                int err = (int)NativeMethods.GetLastError();
                throw new InvalidOperationException(
                    $"BeginUpdateResource failed for '{peFile}'. " + NativeMethods.GetWin32ErrorMessage(err));
            }

            try
            {
                IntPtr groupType = NativeMethods.MAKEINTRESOURCE(NativeMethods.RT_GROUP_ICON);
                IntPtr iconType = NativeMethods.MAKEINTRESOURCE(NativeMethods.RT_ICON);

                foreach (var image in ico.Images)
                {
                    IntPtr iconName = NativeMethods.MAKEINTRESOURCE(image.Id);
                    GCHandle pin = GCHandle.Alloc(image.Data, GCHandleType.Pinned);
                    try
                    {
                        IntPtr dataPtr = pin.AddrOfPinnedObject();
                        bool ok = NativeMethods.UpdateResource(
                            hUpdate, iconType, iconName, NativeMethods.LANG_NEUTRAL, dataPtr, (uint)image.Data.Length);
                        if (!ok)
                        {
                            int err = (int)NativeMethods.GetLastError();
                            throw new InvalidOperationException(
                                $"UpdateResource failed for RT_ICON id={image.Id}. " + NativeMethods.GetWin32ErrorMessage(err));
                        }
                    }
                    finally
                    {
                        pin.Free();
                    }
                }

                IntPtr groupName = NativeMethods.MAKEINTRESOURCE(1);
                GCHandle groupPin = GCHandle.Alloc(groupIconData, GCHandleType.Pinned);
                try
                {
                    IntPtr groupDataPtr = groupPin.AddrOfPinnedObject();
                    bool ok = NativeMethods.UpdateResource(
                        hUpdate, groupType, groupName, NativeMethods.LANG_NEUTRAL, groupDataPtr, (uint)groupIconData.Length);
                    if (!ok)
                    {
                        int err = (int)NativeMethods.GetLastError();
                        throw new InvalidOperationException(
                            $"UpdateResource failed for RT_GROUP_ICON (id=1). " + NativeMethods.GetWin32ErrorMessage(err));
                    }
                }
                finally
                {
                    groupPin.Free();
                }

                bool committed = NativeMethods.EndUpdateResource(hUpdate, fDiscard: false);
                if (!committed)
                {
                    int err = (int)NativeMethods.GetLastError();
                    throw new InvalidOperationException(
                        $"EndUpdateResource failed to commit changes to '{peFile}'. " + NativeMethods.GetWin32ErrorMessage(err));
                }

                hUpdate = IntPtr.Zero;
            }
            finally
            {
                if (hUpdate != IntPtr.Zero)
                    NativeMethods.EndUpdateResource(hUpdate, fDiscard: true);
            }
        }

        private static void CopyOrMoveFile(string source, string destination)
        {
            if (File.Exists(destination))
            {
                try
                {
                    using (var fs = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        fs.Close();
                    File.Delete(destination);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"Output file '{destination}' exists and appears to be locked. Inner error: {ex.Message}", ex);
                }
            }

            File.Copy(source, destination, overwrite: true);
        }

        /// <summary>
        /// Validates that the specified executable has a group icon resource and
        /// optionally verifies the executable can start.
        /// </summary>
        public static ValidationResult Validate(string exePath, bool launchTest = false)
        {
            if (string.IsNullOrEmpty(exePath)) throw new ArgumentNullException(nameof(exePath));
            if (!File.Exists(exePath)) throw new FileNotFoundException($"Executable not found: {exePath}", exePath);

            var result = new ValidationResult { ExePath = exePath };

            IntPtr hModule = NativeMethods.LoadLibraryEx(exePath, IntPtr.Zero, NativeMethods.LOAD_LIBRARY_AS_DATAFILE);
            if (hModule == IntPtr.Zero)
            {
                int err = (int)NativeMethods.GetLastError();
                result.ResourceEnumerationError = NativeMethods.GetWin32ErrorMessage(err);
                return result;
            }

            try
            {
                var resourceTypes = new List<string>();
                var resourceNames = new Dictionary<string, List<string>>();

                NativeMethods.EnumResourceTypes(hModule, (module, type, param) =>
                {
                    string typeName = ResourceIdToString(type);
                    resourceTypes.Add(typeName);

                    var names = new List<string>();
                    NativeMethods.EnumResourceNames(hModule, type, (mod, t, name, p) =>
                    {
                        names.Add(ResourceIdToString(name));
                        return true;
                    }, IntPtr.Zero);

                    resourceNames[typeName] = names;
                    return true;
                }, IntPtr.Zero);

                result.ResourceTypes = resourceTypes;
                result.ResourceNames = resourceNames;

                string groupIconType = NativeMethods.RT_GROUP_ICON.ToString();
                if (resourceNames.ContainsKey(groupIconType))
                {
                    result.HasGroupIcon = true;
                    var groupNames = resourceNames[groupIconType];
                    result.HasMainIcon = groupNames.Contains("1") || groupNames.Contains(MAINICON_NAME);
                }

                string iconType = NativeMethods.RT_ICON.ToString();
                if (resourceNames.ContainsKey(iconType))
                {
                    result.HasIcons = true;
                    result.IconCount = resourceNames[iconType].Count;
                }
            }
            catch (Exception ex)
            {
                result.ResourceEnumerationError = ex.Message;
            }
            finally
            {
                NativeMethods.FreeLibrary(hModule);
            }

            if (launchTest)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (var proc = Process.Start(psi))
                    {
                        if (proc != null)
                        {
                            if (proc.WaitForExit(2000))
                            {
                                result.LaunchExitCode = proc.ExitCode;
                                result.LaunchSucceeded = (proc.ExitCode == 0);
                            }
                            else
                            {
                                result.LaunchSucceeded = true;
                                try { proc.Kill(); } catch { }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.LaunchError = ex.Message;
                    result.LaunchSucceeded = false;
                }
            }

            return result;
        }

        private static string ResourceIdToString(IntPtr id)
        {
            if (id == IntPtr.Zero)
                return "<null>";
            int value = id.ToInt32();
            if ((value >> 16) == 0)
                return value.ToString();
            return Marshal.PtrToStringUni(id);
        }
    }

    /// <summary>Result of validating an executable's injected icon resources.</summary>
    public class ValidationResult
    {
        public string ExePath { get; set; }
        public List<string> ResourceTypes { get; set; } = new List<string>();
        public Dictionary<string, List<string>> ResourceNames { get; set; } = new Dictionary<string, List<string>>();
        public bool HasGroupIcon { get; set; }
        public bool HasMainIcon { get; set; }
        public bool HasIcons { get; set; }
        public int IconCount { get; set; }
        public string ResourceEnumerationError { get; set; }
        public bool LaunchSucceeded { get; set; }
        public int? LaunchExitCode { get; set; }
        public string LaunchError { get; set; }

        public override string ToString()
        {
            var lines = new List<string>
            {
                $"Executable: {ExePath}",
                $"Has RT_GROUP_ICON: {HasGroupIcon}",
                $"Has MAINICON: {HasMainIcon}",
                $"Has RT_ICON: {HasIcons} (count: {IconCount})",
            };

            if (ResourceEnumerationError != null)
                lines.Add($"Resource enumeration error: {ResourceEnumerationError}");

            if (LaunchExitCode.HasValue || LaunchError != null || LaunchSucceeded)
            {
                lines.Add($"Launch test: {(LaunchSucceeded ? "OK" : "FAILED")}");
                if (LaunchExitCode.HasValue) lines.Add($"  Exit code: {LaunchExitCode}");
                if (LaunchError != null) lines.Add($"  Error: {LaunchError}");
            }

            if (ResourceTypes.Count > 0)
            {
                lines.Add("Resource types: " + string.Join(", ", ResourceTypes));
                foreach (var kvp in ResourceNames)
                    lines.Add($"  {kvp.Key}: [{string.Join(", ", kvp.Value)}]");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }
}
