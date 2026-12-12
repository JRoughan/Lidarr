"""Small removable scheduler; TERM pauses future runs without interrupting deployment."""
from pathlib import Path
import signal
import subprocess
import threading
import time

root = Path(__file__).resolve().parent.parent
stopping = threading.Event()
signal.signal(signal.SIGTERM, lambda *_: stopping.set())
signal.signal(signal.SIGINT, lambda *_: stopping.set())
stopping.wait(2)  # Let the installer release its deployment lock after starting us.
while not stopping.is_set() and not (root / 'disabled').exists():
    (root / 'scheduler-heartbeat').write_text(str(time.time()))
    subprocess.run(['python3', str(root / 'bin/local_ci.py'), 'check', '--root', str(root)], check=False)
    stopping.wait(300)
