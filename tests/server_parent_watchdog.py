"""Verify a launched room exits after its parent process disappears."""
import os
from pathlib import Path
import socket
import subprocess
import sys
import time

root = Path(__file__).resolve().parents[1]
server_exe = root / 'dist/room-server/ForgeLink.Room.exe'
creation = getattr(subprocess, 'CREATE_NO_WINDOW', 0)
with socket.socket() as probe:
    probe.bind(('127.0.0.1', 0))
    port = probe.getsockname()[1]
parent = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)'], creationflags=creation)
env = os.environ.copy()
env['FORGELINK_ROOM_KEY'] = 'parent-watchdog-test-secret'
env['FORGELINK_PARENT_PID'] = str(parent.pid)
server = subprocess.Popen([str(server_exe), '127.0.0.1', str(port), 'test_scene'],
                          env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=creation)
try:
    line = server.stdout.readline().decode()
    assert 'listening' in line, f'server failed to start: {line}'
    parent.terminate()
    parent.wait(timeout=5)
    server.wait(timeout=10)
    assert server.returncode == 0, f'server exited with {server.returncode}'
    print('PASS: room server exits after parent process ends')
finally:
    if parent.poll() is None:
        parent.terminate()
        parent.wait(timeout=5)
    if server.poll() is None:
        server.terminate()
        server.wait(timeout=5)
