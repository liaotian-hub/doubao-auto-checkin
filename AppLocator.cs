using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace DailyCheckIn
{
    public static class AppLocator
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "DoubaoAutoCheckInAssistant";

        public static string FindDoubaoExe()
        {
            return FindAppExe(
                new[] { "豆包", "Doubao" },
                new[] { "Doubao.exe" },
                new[]
                {
                    @"豆包\Doubao\Doubao.exe",
                    @"Doubao\Doubao.exe",
                    @"Programs\Doubao\Doubao.exe"
                });
        }

        public static void SetAutoStart(bool enabled, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    // Clean up legacy key if present
                    if (key.GetValue("DailyCheckInAssistant") != null)
                        key.DeleteValue("DailyCheckInAssistant", false);

                    if (enabled)
                    {
                        key.SetValue(AutoStartValueName, "\"" + exePath + "\" --autostart");
                    }
                    else
                    {
                        if (key.GetValue(AutoStartValueName) != null)
                            key.DeleteValue(AutoStartValueName, false);
                    }
                }
            }
            catch { }
        }

        private static string FindAppExe(string[] nameKeywords, string[] exeNames, string[] relativeGuesses)
        {
            // 1. Scan Desktop & Start Menu shortcuts (.lnk)
            var shortcutDirs = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
            };

            foreach (var dir in shortcutDirs)
            {
                string found = SearchShortcuts(dir, nameKeywords, exeNames);
                if (!string.IsNullOrEmpty(found)) return found;
            }

            // 2. Scan Uninstall registry keys
            string regFound = SearchRegistryUninstall(nameKeywords, exeNames);
            if (!string.IsNullOrEmpty(regFound)) return regFound;

            // 3. Scan common drives and LocalAppData / ProgramFiles
            var baseDirs = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                {
                    baseDirs.Add(drive.RootDirectory.FullName);
                    baseDirs.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files"));
                    baseDirs.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)"));
                }
            }

            foreach (var baseDir in baseDirs)
            {
                if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir)) continue;
                foreach (var rel in relativeGuesses)
                {
                    try
                    {
                        string candidate = Path.Combine(baseDir, rel);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch { }
                }
            }

            return "";
        }

        private static string SearchShortcuts(string rootDir, string[] nameKeywords, string[] exeNames)
        {
            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return "";
            try
            {
                var files = Directory.GetFiles(rootDir, "*.lnk", SearchOption.AllDirectories);
                foreach (var lnk in files)
                {
                    string fileName = Path.GetFileNameWithoutExtension(lnk);
                    if (fileName.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        fileName.IndexOf("卸载", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    bool matched = false;
                    foreach (var kw in nameKeywords)
                    {
                        if (fileName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (!matched) continue;

                    string target = ResolveShortcutTarget(lnk);
                    if (!string.IsNullOrEmpty(target) && File.Exists(target))
                    {
                        string targetFile = Path.GetFileName(target);
                        foreach (var exe in exeNames)
                        {
                            if (string.Equals(targetFile, exe, StringComparison.OrdinalIgnoreCase))
                                return target;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        private static string ResolveShortcutTarget(string shortcutPath)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return "";
                object shell = Activator.CreateInstance(shellType);
                object sc = shellType.InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
                if (sc == null) return "";
                object targetObj = sc.GetType().InvokeMember("TargetPath",
                    System.Reflection.BindingFlags.GetProperty, null, sc, null);
                return targetObj != null ? targetObj.ToString() : "";
            }
            catch
            {
                return "";
            }
        }

        private static string SearchRegistryUninstall(string[] nameKeywords, string[] exeNames)
        {
            var roots = new[]
            {
                new Tuple<RegistryKey, string>(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                new Tuple<RegistryKey, string>(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                new Tuple<RegistryKey, string>(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
            };

            foreach (var r in roots)
            {
                try
                {
                    using (var key = r.Item1.OpenSubKey(r.Item2))
                    {
                        if (key == null) continue;
                        foreach (var subName in key.GetSubKeyNames())
                        {
                            using (var sub = key.OpenSubKey(subName))
                            {
                                if (sub == null) continue;
                                string displayName = Convert.ToString(sub.GetValue("DisplayName") ?? "");
                                bool matched = false;
                                foreach (var kw in nameKeywords)
                                {
                                    if (displayName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        matched = true;
                                        break;
                                    }
                                }
                                if (!matched) continue;

                                string icon = Convert.ToString(sub.GetValue("DisplayIcon") ?? "").Trim('"');
                                if (icon.Contains(",")) icon = icon.Substring(0, icon.IndexOf(',')).Trim('"');
                                if (File.Exists(icon) && MatchesExeName(icon, exeNames)) return icon;

                                string loc = Convert.ToString(sub.GetValue("InstallLocation") ?? "").Trim('"');
                                if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                                {
                                    foreach (var exe in exeNames)
                                    {
                                        string candidate = Path.Combine(loc, exe);
                                        if (File.Exists(candidate)) return candidate;
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            return "";
        }

        private static bool MatchesExeName(string path, string[] exeNames)
        {
            string file = Path.GetFileName(path);
            foreach (var exe in exeNames)
            {
                if (string.Equals(file, exe, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
