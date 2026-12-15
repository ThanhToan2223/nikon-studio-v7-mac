using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIPhotoManagerPro.Services
{
    public enum SafeDeleteMode
    {
        SafeTrashFolder = 0,   // Move to _RAC_TAM inside source folder (instant 1-click Undo)
        WindowsRecycleBin = 1, // Send to OS Trash (macOS Trash / Windows Recycle Bin)
        Permanent = 2          // Permanent File.Delete
    }

    public class UndoFileRecord
    {
        public string OriginalPath { get; set; } = "";
        public string TrashPath { get; set; } = "";
    }

    public class UndoBatch
    {
        public string Description { get; set; } = "";
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public List<UndoFileRecord> Files { get; set; } = new();
    }

    public static class SafeDeleteService
    {
        private static readonly object _sync = new();
        private static readonly Stack<UndoBatch> _undoStack = new();

        public static SafeDeleteMode CurrentMode { get; set; } = SafeDeleteMode.SafeTrashFolder;

        public static int UndoCount
        {
            get { lock (_sync) return _undoStack.Count; }
        }

        public static string? LastUndoDescription
        {
            get { lock (_sync) return _undoStack.Count > 0 ? _undoStack.Peek().Description : null; }
        }

        public static (int DeletedCount, string ModeLabel) DeleteFilesSafely(IEnumerable<string> filePaths, string description = "Xóa tệp ảnh")
        {
            var uniquePaths = filePaths
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (uniquePaths.Count == 0)
                return (0, "");

            int count = 0;

            if (CurrentMode == SafeDeleteMode.SafeTrashFolder)
            {
                var batch = new UndoBatch { Description = description };

                foreach (string srcPath in uniquePaths)
                {
                    try
                    {
                        string dir = Path.GetDirectoryName(srcPath) ?? "";
                        string trashDir = Path.Combine(dir, "_RAC_TAM");
                        Directory.CreateDirectory(trashDir);

                        string fileName = Path.GetFileName(srcPath);
                        string dstPath = Path.Combine(trashDir, fileName);
                        if (File.Exists(dstPath))
                        {
                            string baseName = Path.GetFileNameWithoutExtension(fileName);
                            string ext = Path.GetExtension(fileName);
                            dstPath = Path.Combine(trashDir, $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmssfff}{ext}");
                        }

                        File.Move(srcPath, dstPath);
                        batch.Files.Add(new UndoFileRecord
                        {
                            OriginalPath = srcPath,
                            TrashPath = dstPath
                        });
                        count++;
                    }
                    catch { }
                }

                if (batch.Files.Count > 0)
                {
                    lock (_sync)
                    {
                        _undoStack.Push(batch);
                    }
                }

                return (count, "Thùng rác tạm (_RAC_TAM)");
            }
            else if (CurrentMode == SafeDeleteMode.WindowsRecycleBin)
            {
                foreach (string srcPath in uniquePaths)
                {
                    try
                    {
                        if (PlatformHelper.MoveToSystemTrash(srcPath))
                            count++;
                    }
                    catch { }
                }
                string label = PlatformHelper.IsMacOS ? "Thùng rác macOS (Trash)" : "Thùng rác hệ thống (Recycle Bin)";
                return (count, label);
            }
            else
            {
                foreach (string srcPath in uniquePaths)
                {
                    try
                    {
                        try { File.SetAttributes(srcPath, FileAttributes.Normal); } catch { }
                        File.Delete(srcPath);
                        count++;
                    }
                    catch { }
                }
                return (count, "Xóa vĩnh viễn");
            }
        }

        public static (int RestoredCount, string Description) UndoLastDelete()
        {
            UndoBatch batch;
            lock (_sync)
            {
                if (_undoStack.Count == 0)
                    return (0, "");
                batch = _undoStack.Pop();
            }
            int restored = 0;

            foreach (var rec in batch.Files)
            {
                try
                {
                    if (File.Exists(rec.TrashPath))
                    {
                        string? origDir = Path.GetDirectoryName(rec.OriginalPath);
                        if (!string.IsNullOrEmpty(origDir))
                            Directory.CreateDirectory(origDir);

                        if (!File.Exists(rec.OriginalPath))
                        {
                            File.Move(rec.TrashPath, rec.OriginalPath);
                            restored++;
                        }
                    }
                }
                catch { }
            }

            try
            {
                var dirs = batch.Files
                    .Select(f => Path.GetDirectoryName(f.TrashPath))
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string? d in dirs)
                {
                    if (d != null && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any())
                    {
                        Directory.Delete(d);
                    }
                }
            }
            catch { }

            return (restored, batch.Description);
        }

        public static int EmptySafeTrashFolder(string sourceFolder)
        {
            string trashDir = Path.Combine(sourceFolder, "_RAC_TAM");
            if (!Directory.Exists(trashDir)) return 0;

            int removed = 0;
            foreach (string file in Directory.EnumerateFiles(trashDir))
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch { }
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(trashDir).Any())
                    Directory.Delete(trashDir);
            }
            catch { }

            lock (_sync)
            {
                _undoStack.Clear();
            }
            return removed;
        }
    }
}
