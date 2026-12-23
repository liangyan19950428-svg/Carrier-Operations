"""Archive the current committed source, excluding untracked and ignored files."""
import hashlib
import subprocess
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def main():
    if subprocess.check_output(["git", "status", "--porcelain"], cwd=ROOT):
        raise SystemExit("Commit your changes or use a clean clone before exporting.")
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    output = ROOT / "outputs" / f"CarrierOperations-{commit[:12]}-source.zip"
    output.parent.mkdir(parents=True, exist_ok=True)
    subprocess.run(["git", "archive", "--format=zip", "-o", str(output), commit],
                   cwd=ROOT, check=True)
    with zipfile.ZipFile(output) as archive:
        if archive.testzip() or archive.comment.decode() != commit:
            raise RuntimeError("Source archive verification failed.")
        if any(Path(n).suffix.lower() in {".dll", ".exe", ".gz", ".log", ".pdb", ".bundle"}
               for n in archive.namelist()):
            raise RuntimeError("Unexpected binary or private file in the committed tree.")
    print(output)
    print("SHA256", hashlib.sha256(output.read_bytes()).hexdigest())


if __name__ == "__main__":
    main()
