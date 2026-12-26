"""Fixtures for several test files. pytest finds this file by its name."""

import shutil
import socket
import subprocess
import sys
import time
from collections.abc import Iterator
from pathlib import Path

import pytest

AZURITE = shutil.which("azurite")


def free_port() -> int:
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


def wait_until_open(port: int) -> None:
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        with socket.socket() as probe:
            if probe.connect_ex(("127.0.0.1", port)) == 0:
                return
        time.sleep(0.2)
    raise TimeoutError("Azurite didn't start")


@pytest.fixture(scope="session")
def azurite_url(tmp_path_factory: pytest.TempPathFactory) -> Iterator[str]:
    """Starts Azurite on free ports, with its data in a temporary folder, and stops it afterwards."""
    if AZURITE is None:
        pytest.skip("Azurite isn't installed")
    folder: Path = tmp_path_factory.mktemp("azurite")
    blob, queue, table = free_port(), free_port(), free_port()
    ports = ["--blobPort", str(blob), "--queuePort", str(queue), "--tablePort", str(table)]
    process = subprocess.Popen(
        [AZURITE, "--silent", "--skipApiVersionCheck", "--location", str(folder), *ports],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
    try:
        wait_until_open(table)
        yield f"http://127.0.0.1:{table}/devstoreaccount1"
    finally:
        if sys.platform == "win32":  # azurite is a .cmd file there: stop the node process under it too
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True, check=False)
        else:
            process.terminate()
        process.wait(timeout=10)
