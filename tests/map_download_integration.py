"""Exercise saved-map transfer over real local TCP without starting the editor."""
import base64
import hashlib
import os
from pathlib import Path
import shutil
import socket
import subprocess
import time
import uuid
from room_integration import Client, KEY, MOD_VERSION, PREVIOUS_MOD_VERSION

root = Path(__file__).resolve().parents[1]
tests_root = (root / 'work' / 'map-transfer-tests').resolve()
case = tests_root / uuid.uuid4().hex
module = case / 'module'
scene_dir = module / 'SceneObj' / 'host_scene'
terrain_dir = module / 'SceneEditData' / 'host_scene'
scene_dir.mkdir(parents=True)
terrain_dir.mkdir(parents=True)
(scene_dir / 'scene.xscene').write_text('<scene name="host_scene"/>', encoding='utf-8')
(scene_dir / 'terrain.bin').write_bytes(os.urandom(45000))
(terrain_dir / 'empty.bin').write_bytes(b'')
dll = root / 'src/ForgeLink.Room/bin/Release/net8.0/ForgeLink.Room.dll'
with socket.socket() as reservation:
    reservation.bind(('127.0.0.1', 0))
    port = reservation.getsockname()[1]
env = os.environ.copy()
env['FORGELINK_ROOM_KEY'] = KEY
env['FORGELINK_MAP_MODULE_DIR'] = str(module)
server = subprocess.Popen(['dotnet', str(dll), '127.0.0.1', str(port), 'host_scene'],
                          env=env, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
try:
    deadline = time.monotonic() + 5
    while True:
        try:
            probe = Client(port)
            probe.close()
            break
        except OSError:
            if time.monotonic() > deadline or server.poll() is not None:
                raise RuntimeError('room server did not start')
            time.sleep(.05)
    for key, version in [('wrong-key', MOD_VERSION), (KEY, PREVIOUS_MOD_VERSION)]:
        denied = Client(port)
        denied.send(type='map_download', protocol=2, key=key, modVersion=version, gameVersion='v1.5.7')
        assert denied.read()['code'] == 'handshake_rejected'
        denied.close()
    client = Client(port)
    # No local scene name is supplied: this request starts from an empty editor.
    client.send(type='map_download', protocol=2, key=KEY, modVersion=MOD_VERSION, gameVersion='v1.5.7')
    message = client.read()
    assert message['type'] == 'map_manifest'
    manifest = message['manifest']
    assert manifest['scene'] == 'host_scene' and len(manifest['files']) == 3
    expected = [(module / item['path']).read_bytes() for item in manifest['files']]
    # The host can save a newer version even before the guest requests chunks.
    (scene_dir / 'terrain.bin').write_bytes(os.urandom(49000))
    client.send(type='map_request_files')
    received = [bytearray() for _ in manifest['files']]
    ends = set()
    while True:
        message = client.read()
        kind = message['type']
        if kind == 'map_complete':
            break
        assert kind != 'map_error', message
        index = message['index']
        if kind == 'map_file_end':
            ends.add(index)
        else:
            assert kind == 'map_chunk' and message['offset'] == len(received[index])
            chunk = base64.b64decode(message['data'], validate=True)
            assert 0 < len(chunk) <= 12 * 1024
            received[index].extend(chunk)
    assert len(ends) == len(received)
    for info, data, original in zip(manifest['files'], received, expected):
        assert len(data) == info['size'] and hashlib.sha256(data).hexdigest() == info['sha256']
        assert bytes(data) == original
    client.sock.settimeout(.25)
    try:
        assert client.sock.recv(1, socket.MSG_PEEK) != b'', 'server closed before download receipt'
        raise AssertionError('unexpected data after map completion')
    except socket.timeout:
        pass  # The host must wait until the verified-download receipt arrives.
    client.sock.settimeout(3)
    client.send(type='map_ack')
    assert client.read()['type'] == 'map_acknowledged'
    client.send(type='map_done')
    assert client.sock.recv(1) == b'', 'server did not close after download receipt'
    client.close()
    print('PASS: authenticated saved-map download, scene-independent request and streamed integrity')
finally:
    server.terminate()
    try:
        server.wait(timeout=5)
    except subprocess.TimeoutExpired:
        server.kill()
        server.wait()
    target = case.resolve()
    if target.parent != tests_root or target.name != case.name or target.is_symlink():
        raise RuntimeError('refusing to remove an unexpected test directory')
    shutil.rmtree(target)
