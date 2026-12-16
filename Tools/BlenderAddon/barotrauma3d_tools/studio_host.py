"""One acknowledged request at a time, polled by Studio's main-thread timer."""

import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import time


def host_command(path):
    if not path.is_file():
        raise RuntimeError("Set the Studio preview host in Barotrauma 3D preferences.")
    if path.suffix.lower() != ".dll":
        return [str(path)]
    dotnet = shutil.which("dotnet")
    if not dotnet:
        raise RuntimeError("Install the .NET 8 runtime or select a self-contained Studio preview host.")
    return [dotnet, str(path)]


class PreviewHost:
    def __init__(self, command):
        self.directory = tempfile.TemporaryDirectory(prefix="b3d-studio-")
        self.root = Path(self.directory.name)
        self.next_id = 0
        self.pending = None
        self.deadline = 0
        try:
            self.process = subprocess.Popen(
                [*command, str(self.root)], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
        except Exception:
            self.directory.cleanup()
            raise

    def send(self, kind, **fields):
        if self.pending is not None:
            raise RuntimeError("The preview host is still processing a request.")
        self.next_id += 1
        temporary = self.root / "request.tmp"
        temporary.write_text(json.dumps({"id": self.next_id, "type": kind, **fields}, allow_nan=False), encoding="utf-8")
        # Windows briefly locks a file the host or a scanner has open. Retry the rename.
        for attempt in range(20):
            try:
                temporary.replace(self.root / "request.json")
                break
            except PermissionError:
                if attempt == 19:
                    raise
                time.sleep(0.005)
        self.pending = self.next_id
        self.deadline = time.monotonic() + 5

    def poll(self):
        if self.process.poll() is not None:
            raise RuntimeError(f"Studio preview host exited with code {self.process.returncode}.")
        reply = self.root / "reply.json"
        if not reply.exists():
            if self.pending is not None and time.monotonic() >= self.deadline:
                raise RuntimeError("Studio preview host timed out.")
            return None
        try:
            if reply.stat().st_size > 64 * 1024:
                raise RuntimeError("Studio preview host returned an oversized reply.")
            text = reply.read_text(encoding="utf-8")
            reply.unlink()
        except (FileNotFoundError, PermissionError):
            # The host's rename or a scanner still holds the file. Read it on a later poll.
            if self.pending is not None and time.monotonic() >= self.deadline:
                raise RuntimeError("Studio preview host timed out.")
            return None
        data = json.loads(text)
        if data.get("id") != self.pending:
            raise RuntimeError("Studio preview host returned an unexpected response.")
        self.pending = None
        return data

    def close(self):
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(timeout=0.5)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait()
        self.directory.cleanup()


def revision(xml):
    return hashlib.sha256(xml.encode("utf-8")).hexdigest()
