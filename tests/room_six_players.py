"""Six peers get different random person prefabs; a seventh is rejected."""
import os
from pathlib import Path
import socket
import subprocess
import time
from room_integration import Client, FRAME, KEY, MOD_VERSION

root = Path(__file__).resolve().parents[1]
dll = root / 'src/ForgeLink.Room/bin/Release/net8.0/ForgeLink.Room.dll'
with socket.socket() as reservation:
    reservation.bind(('127.0.0.1', 0))
    port = reservation.getsockname()[1]
env = os.environ.copy()
env['FORGELINK_ROOM_KEY'] = KEY
server = subprocess.Popen(['dotnet', str(dll), '127.0.0.1', str(port), 'test_scene'],
                          env=env, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
clients = []
try:
    for _ in range(100):
        try:
            first = Client(port)
            clients.append(first)
            break
        except OSError:
            assert server.poll() is None, server.stderr.read().decode()
            time.sleep(.05)
    else:
        raise AssertionError('server failed to start')

    identities = []
    before_six = None
    for i in range(6):
        client = first if i == 0 else Client(port)
        if i: clients.append(client)
        client.send(type='hello', protocol=2, modVersion=MOD_VERSION, gameVersion='v1.5.7', key=KEY, scene='test_scene')
        snapshot = client.read()
        assert snapshot['type'] == 'snapshot'
        client.send(type='peer_ready')
        for _ in range(50):
            if len(snapshot['avatars']) == i: break
            time.sleep(.02)
            client.send(type='snapshot')
            while True:
                message = client.read()
                if message['type'] == 'snapshot':
                    snapshot = message
                    break
        assert len(snapshot['avatars']) == i
        assert len({x['prefab'] for x in snapshot['avatars']}) == i
        identities.append(snapshot['peerId'])
        if i == 5: before_six = {x['peerId']: x['prefab'] for x in snapshot['avatars']}
        client.send(type='camera', pose=FRAME)

    rejected = Client(port)
    clients.append(rejected)
    rejected.send(type='hello', protocol=2, modVersion=MOD_VERSION, gameVersion='v1.5.7', key=KEY, scene='test_scene')
    assert rejected.read()['code'] == 'room_full'
    observed = {}
    while len(observed) < 5:
        msg = first.read()
        if msg['type'] == 'camera': observed[msg['peerId']] = msg['prefab']
    models = set(before_six.values()) | set(observed.values())
    assert len(models) == 6

    removed_id = identities[2]
    freed_prefab = before_six[removed_id]
    clients[2].close()
    while True:
        msg = first.read()
        if msg['type'] == 'camera_remove' and msg['peerId'] == removed_id: break
    replacement = Client(port)
    clients.append(replacement)
    replacement.send(type='hello', protocol=2, modVersion=MOD_VERSION, gameVersion='v1.5.7', key=KEY, scene='test_scene')
    snapshot = replacement.read()
    assert snapshot['type'] == 'snapshot' and len(snapshot['avatars']) == 5
    replacement.send(type='peer_ready')
    replacement.send(type='camera', pose=FRAME)
    while True:
        msg = first.read()
        if msg['type'] == 'camera' and msg['peerId'] == snapshot['peerId']: break
    assert msg['prefab'] == freed_prefab
    print('PASS: six unique randomized models, seventh rejected, freed model reused')
finally:
    for client in clients:
        client.close()
    server.terminate()
    server.wait(timeout=5)
