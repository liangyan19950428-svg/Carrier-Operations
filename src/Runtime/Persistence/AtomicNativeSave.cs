using System;
using System.IO;

namespace CarrierOperations.Runtime.Persistence
{
    /// <summary>One native save transaction. The original file is never deleted as a fallback.</summary>
    public sealed class AtomicNativeSave
    {
        private readonly string directory;
        private readonly string ownedFileName;
        private bool committed;
        public string OriginalPath { get; private set; }
        public string TemporaryPath { get; private set; }

        private AtomicNativeSave(string destination)
        {
            OriginalPath = Path.GetFullPath(destination);
            directory = Path.GetDirectoryName(OriginalPath);
            if (String.IsNullOrEmpty(directory) || !Directory.Exists(directory) ||
                String.IsNullOrEmpty(Path.GetFileName(OriginalPath)))
                throw new IOException("The save destination directory is unavailable.");
            ownedFileName = ".carrier-save-" + Guid.NewGuid().ToString("N") + "-" +
                Path.GetFileName(OriginalPath);
            // Keep the entire original basename suffix, including .json.gz.
            TemporaryPath = Path.GetFullPath(Path.Combine(directory, ownedFileName));
            VerifyOwnedPath();
        }

        public static AtomicNativeSave Begin(string destination)
        {
            AtomicNativeSave attempt = new AtomicNativeSave(destination);
            // Reserve a new, uniquely owned file. Native saving later truncates only this file.
            using (new FileStream(attempt.TemporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            return attempt;
        }

        private void VerifyOwnedPath()
        {
            if (!String.Equals(Path.GetDirectoryName(TemporaryPath), directory, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileName(TemporaryPath), ownedFileName, StringComparison.Ordinal) ||
                String.Equals(TemporaryPath, OriginalPath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Refusing to touch a path outside this save transaction.");
        }

        public void Commit()
        {
            if (committed) throw new InvalidOperationException("The native save transaction was already committed.");
            VerifyOwnedPath();
            if (!File.Exists(TemporaryPath)) throw new IOException("The native save did not create its temporary output.");
            if (new FileInfo(TemporaryPath).Length == 0)
                throw new IOException("The native save returned no data; the existing save was preserved.");
            if (File.Exists(OriginalPath))
                File.Replace(TemporaryPath, OriginalPath, null);
            else
                File.Move(TemporaryPath, OriginalPath);
            committed = true;
        }

        /// <summary>Only the exact file created by this attempt can be removed.</summary>
        public void Discard()
        {
            if (committed) return;
            VerifyOwnedPath();
            if (File.Exists(TemporaryPath)) File.Delete(TemporaryPath);
        }
    }
}
