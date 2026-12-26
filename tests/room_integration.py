"""Real-socket integration test for the prototype room; Python 3, no packages."""
import json
import os
from pathlib import Path
import socket
import subprocess
import time
import uuid
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / 'src/ForgeLink.Room/bin/Release/net8.0/ForgeLink.Room.dll'
KEY = 'integration-test-secret'
MOD_VERSION = ET.parse(ROOT / 'src/ForgeLink.Editor/SubModule.xml').find('Version').attrib['value'].lstrip('v')
PREVIOUS_MOD_VERSION = '0.5.13'
FRAME = [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 20, 30]


class Client:
    def __init__(self, port):
        self.sock = socket.create_connection(('127.0.0.1', port), timeout=3)
        self.sock.settimeout(3)
        self.file = self.sock.makefile('rb')

    def send(self, **message):
        self.sock.sendall((json.dumps(message) + '\n').encode())

    def read(self):
        line = self.file.readline()
        assert line, 'connection closed unexpectedly'
        return json.loads(line)

    def close(self):
        self.file.close()
        self.sock.close()


def ready(client, *existing):
    client.send(type='peer_ready')
    for member in (client, *existing):
        roster = member.read()
        assert roster['type'] == 'roster' and len(roster['members']) == len(existing) + 1, roster


def main():
    assert DLL.is_file(), 'Build Release first'
    with socket.socket() as s:
        s.bind(('127.0.0.1', 0))
        port = s.getsockname()[1]
    env = os.environ.copy()
    env['FORGELINK_ROOM_KEY'] = KEY
    public_bind = subprocess.run(['dotnet', str(DLL), '0.0.0.0', str(port), 'test_scene'],
                                 env=env, capture_output=True, timeout=5)
    assert public_bind.returncode != 0 and b'loopback' in public_bind.stderr
    server = subprocess.Popen(['dotnet', str(DLL), '127.0.0.1', str(port), 'test_scene'],
                              env=env, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    clients = []
    try:
        for _ in range(100):
            try:
                client = Client(port)
                clients.append(client)
                break
            except OSError:
                assert server.poll() is None, server.stderr.read().decode()
                time.sleep(.05)
        else:
            raise AssertionError('server failed to start')

        client.send(type='hello', protocol=2, modVersion=MOD_VERSION, gameVersion='v1.5.7', key='wrong password', scene='test_scene')
        assert client.read()['code'] == 'handshake_rejected'
        for mod_version, game_version in [(PREVIOUS_MOD_VERSION, 'v1.5.7'), (MOD_VERSION, 'v1.5.6')]:
            incompatible = Client(port)
            clients.append(incompatible)
            incompatible.send(type='hello', protocol=2, modVersion=mod_version, gameVersion=game_version, key=KEY, scene='test_scene')
            assert incompatible.read()['code'] == 'handshake_rejected'
        for _ in range(2):
            c = Client(port)
            clients.append(c)
            c.send(type='hello', protocol=2, modVersion=MOD_VERSION, gameVersion='v1.5.7', key=KEY, scene='test_scene')
            assert c.read()['type'] == 'snapshot'
        a, b = clients[-2:]
        ready(a)
        ready(b, a)
        a.send(type='camera', pose=FRAME)
        camera = b.read()
        assert camera['type'] == 'camera' and camera['pose'] == FRAME
        assert camera['prefab'] in ('crowd_man_a', 'crowd_man_b', 'crowd_man_c', 'crowd_woman_a', 'crowd_woman_b', 'crowd_woman_c')
        a.send(type='camera', pose=FRAME[:-1] + [32])
        moved = b.read()
        assert moved['peerId'] == camera['peerId'] and moved['prefab'] == camera['prefab'] and moved['pose'][-1] == 32
        entity = str(uuid.uuid4())
        request = str(uuid.uuid4())
        a.send(type='create', id=entity, prefab='barrel_a', frame=FRAME, requestId=request)
        created_a, created_b = a.read(), b.read()
        assert created_a == created_b and created_a['entity']['revision'] == 1

        a.send(type='presence', id=entity, mode='rotate')
        presence = b.read()
        assert presence['type'] == 'presence' and presence['id'] == entity and presence['mode'] == 'rotate'

        b.send(type='update', id=entity, frame=FRAME[:-1] + [31], revision=1, requestId=str(uuid.uuid4()))
        updated_a, updated_b = a.read(), b.read()
        assert updated_a == updated_b and updated_a['entity']['frame'][-1] == 31
        a.send(type='delete', id=entity, revision=1, requestId=str(uuid.uuid4()))
        assert a.read()['code'] == 'revision_conflict'

        late = Client(port)
        clients.append(late)
        late.send(type='hello', protocol=2, modVersion=MOD_VERSION, gameVersion='v1.5.7', key=KEY, scene='test_scene')
        snap = late.read()
        assert snap['revision'] == 2 and len(snap['entities']) == 1
        assert snap['entities'][0]['frame'][-1] == 31
        assert len(snap['presence']) == 1 and snap['presence'][0]['id'] == entity
        assert len(snap['avatars']) == 1 and snap['avatars'][0]['peerId'] == camera['peerId']
        assert snap['avatars'][0]['pose'][-1] == 32
        ready(late, a, b)
        a.send(type='delete', id=entity, revision=2, requestId=str(uuid.uuid4()))
        assert b.read()['type'] == 'presence' and late.read()['type'] == 'presence'
        assert all(c.read()['operation'] == 'delete' for c in (a, b, late))
        late.send(type='snapshot')
        tombstones = late.read()['entities']
        assert len(tombstones) == 1 and tombstones[0]['id'] == entity and tombstones[0]['deleted']
        a.send(type='create', id=str(uuid.uuid4()), prefab='bad name', frame=FRAME, requestId=str(uuid.uuid4()))
        assert a.read()['code'] == 'invalid_entity'
        a.send(type='camera', pose=[0] * 12)
        assert a.read()['code'] == 'invalid_camera'
        a.close()
        for other in (b, late):
            assert other.read()['type'] == 'presence'
            removed = other.read()
            assert removed['type'] == 'camera_remove' and removed['peerId'] == camera['peerId']
        print('PASS: version enforcement, camera identity/pose/late-join/removal, presence, conflict, delete')
    finally:
        for c in clients:
            c.close()
        server.terminate()
        server.wait(timeout=5)


if __name__ == '__main__':
    main()
