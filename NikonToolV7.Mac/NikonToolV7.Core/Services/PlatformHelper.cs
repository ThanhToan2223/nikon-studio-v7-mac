using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace AIPhotoManagerPro.Services
{
    public static class PlatformHelper
    {
        public static bool IsMacOS => OperatingSystem.IsMacOS();
        public static bool IsWindows => OperatingSystem.IsWindows();
        public static bool IsLinux => OperatingSystem.IsLinux();

        public static string GetAppDataDirectory()
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (IsMacOS)
                    baseDir = Path.Combine(baseDir, "Library", "Application Support");
            }
            string dir = Path.Combine(baseDir, "NikonStudioTool");
            try
            {
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
            }
            catch { }
            return dir;
        }

        public static void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            try
            {
                url = url.Trim();
                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    url = "https://" + url.TrimStart('/');
                }

                if (IsMacOS)
                {
                    Process.Start(new ProcessStartInfo("open", url) { UseShellExecute = false });
                }
                else if (IsLinux)
                {
                    Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
            }
            catch { }
        }

        public static void OpenFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;
            try
            {
                if (IsMacOS)
                {
                    Process.Start(new ProcessStartInfo("open", $"\"{folderPath}\"") { UseShellExecute = false });
                }
                else if (IsLinux)
                {
                    Process.Start(new ProcessStartInfo("xdg-open", $"\"{folderPath}\"") { UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"") { UseShellExecute = true });
                }
            }
            catch { }
        }

        public static void RevealFileInExplorer(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
            try
            {
                if (IsMacOS)
                {
                    Process.Start(new ProcessStartInfo("open", $"-R \"{filePath}\"") { UseShellExecute = false });
                }
                else if (IsLinux)
                {
                    string? dir = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrEmpty(dir))
                        Process.Start(new ProcessStartInfo("xdg-open", $"\"{dir}\"") { UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
                }
            }
            catch { }
        }

        public static void OpenFileWithDefaultApp(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
            try
            {
                if (IsMacOS)
                {
                    Process.Start(new ProcessStartInfo("open", $"\"{filePath}\"") { UseShellExecute = false });
                }
                else if (IsLinux)
                {
                    Process.Start(new ProcessStartInfo("xdg-open", $"\"{filePath}\"") { UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                }
            }
            catch { }
        }

        /// <summary>
        /// Moves a file to the OS Trash/Recycle Bin across macOS, Windows, and Linux.
        /// </summary>
        public static bool MoveToSystemTrash(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;

            try
            {
                if (IsMacOS)
                {
                    string trashDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        ".Trash");
                    Directory.CreateDirectory(trashDir);
                    string fileName = Path.GetFileName(filePath);
                    string dst = Path.Combine(trashDir, fileName);
                    if (File.Exists(dst))
                    {
                        string baseName = Path.GetFileNameWithoutExtension(fileName);
                        string ext = Path.GetExtension(fileName);
                        dst = Path.Combine(trashDir, $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmssfff}{ext}");
                    }
                    File.Move(filePath, dst);
                    return true;
                }
                else if (IsWindows)
                {
                    // Use PowerShell Shell.Application COM or VB FileIO via pwsh/powershell
                    string escaped = filePath.Replace("'", "''");
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -Command \"Add-Type -AssemblyName Microsoft.VisualBasic; [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile('{escaped}', 'OnlyErrorDialogs', 'SendToRecycleBin')\"",
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using var proc = Process.Start(psi);
                    proc?.WaitForExit(5000);
                    return !File.Exists(filePath);
                }
                else
                {
                    string trashDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        ".local", "share", "Trash", "files");
                    Directory.CreateDirectory(trashDir);
                    string fileName = Path.GetFileName(filePath);
                    string dst = Path.Combine(trashDir, fileName);
                    if (File.Exists(dst))
                    {
                        string baseName = Path.GetFileNameWithoutExtension(fileName);
                        string ext = Path.GetExtension(fileName);
                        dst = Path.Combine(trashDir, $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmssfff}{ext}");
                    }
                    File.Move(filePath, dst);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
