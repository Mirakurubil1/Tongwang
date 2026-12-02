"""Exercise the desktop service and AI CLI with isolated LAN peers."""
import json
import os
import socket
import subprocess
import sys
import tempfile
import time
import secrets
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from zipfile import ZipFile


sys.path.insert(0, str(Path(__file__).resolve().parent))
ROOT = Path(sys.argv[2]).resolve() if sys.argv[1:2] == ['--app-dir'] else Path(__file__).resolve().parent / 'tongwang'
CLI = [str(ROOT/'bin'/'tongwang.exe')] if (ROOT/'bin'/'tongwang.exe').is_file() else [sys.executable, '-B', str(ROOT/'cli.py')]
PYTHON = str(ROOT/'runtime'/'python.exe') if (ROOT/'runtime'/'python.exe').is_file() else sys.executable


def eventually(check, seconds=24):
    until = time.monotonic() + seconds
    while True:
        value = check()
        if value:
            return value
        if time.monotonic() >= until:
            raise AssertionError('Timed out waiting for ' + str(check))
        time.sleep(.24)


class Device:
    def __init__(self, root, name, port):
        self.data = root / name
        self.name = name
        self.port = str(port)
        self.process = None
        self.env = dict(os.environ, TONGWANG_DATA_DIR=str(self.data), PYTHONUTF8='1')

    def cli(self, *args, error=None):
        result = subprocess.run([*CLI, *args, '--json'],
                                env=self.env, capture_output=True, encoding='utf-8', timeout=35)
        assert result.returncode == (1 if error else 0), (args, result.stdout, result.stderr)
        value = json.loads(result.stdout)
        if error:
            assert value['error']['code'] == error, value
        return value

    def start(self):
        self.process = subprocess.Popen([PYTHON, '-u', '-B', str(ROOT / 'node.py'), '--managed',
            '--data-dir', str(self.data), '--interface', '127.0.0.1', '--discovery-port', self.port],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=self.env)
        with ThreadPoolExecutor() as pool:
            try:
                ready = pool.submit(self.process.stdout.readline).result(timeout=15)
            except TimeoutError:
                self.process.kill()
                raise
        assert ready, self.process.stderr.read().decode()
        return json.loads(ready)

    def stop(self):
        if self.process:
            self.process.stdin.close()
            try:
                self.process.wait(timeout=10)
            finally:
                if self.process.poll() is None:
                    self.process.kill()
                    self.process.wait()
            errors = self.process.stderr.read().decode('utf-8')
            assert self.process.returncode == 0, errors
            self.process = None


def legacy_history(root, port):
    from http_fixture import ChatServer
    old, bob, cara = devices = [Device(root, key, port) for key in ('旧主机', '旧乙', '旧丙')]
    cookies = [secrets.token_urlsafe(32) for _ in devices]
    with ChatServer(('127.0.0.1', 0), old.data) as legacy, legacy.connect() as db:
        db.executemany("INSERT INTO people(token,name,ip,last_seen) VALUES(?,?,'127.0.0.1',0)",
                       [(cookie, d.name) for d, cookie in zip(devices, cookies)])
        room = db.execute("INSERT INTO rooms(kind,name,created_at) VALUES('direct','历史话题',1)").lastrowid
        db.executemany('INSERT INTO members(room_id,person_id) VALUES(?,?)', [(room, 2), (room, 3)])
        for number in (1, 2):
            db.execute("INSERT INTO messages(room_id,sender_id,created_at,body,nonce) VALUES(?,2,1,?,?)",
                       (room, '旧消息' + str(number), f'{number:032x}'))
        db.execute('UPDATE members SET cleared_to=1 WHERE person_id=3')
    try:
        for d, cookie in zip(devices, cookies):
            d.env['TONGWANG_PREVIOUS_TOKEN'] = cookie
            d.cli('profile', 'set-name', d.name)
            d.start()
        rows = eventually(lambda: bob.cli('rooms', 'list')['rooms'], seconds=15)
        ref = rows[0]['ref']
        eventually(lambda: len(bob.cli('read', ref)['messages']) == 2)
        old.cli('read', ref, error='ROOM_NOT_FOUND')
        eventually(lambda: cara.cli('rooms', 'list')['rooms'])
        assert [m['body'] for m in eventually(lambda: cara.cli('read', ref)['messages'])] == ['旧消息2']
        old.stop()
        bob.cli('send', ref, '--text', '升级后继续')
        eventually(lambda: len(cara.cli('read', ref)['messages']) == 2)
        print('PASS: previous desktop identities, archived private topic, cleared history, owner offline.')
    finally:
        for d in devices:
            d.stop()


def main():
    assert (ROOT / 'cli.py').is_file(), 'Missing Tongwang CLI entry point'
    with tempfile.TemporaryDirectory() as tmp, socket.socket(type=socket.SOCK_DGRAM) as probe:
        root = Path(tmp)
        probe.bind(('127.0.0.1', 0))
        port = probe.getsockname()[1]
        probe.close()
        a, b, c = devices = [Device(root, name, port) for name in ('小张', '小李', '小王')]
        try:
            for d in devices:
                d.cli('whoami', error='NICKNAME_REQUIRED')
                d.cli('profile', 'set-name', d.name)
                d.start()
            people = eventually(lambda: (p if len(p := a.cli('people', 'list')['people']) == 2 else None))
            ids = {p['name']: p['id'] for p in people}
            assert a.cli('status')['network_ready'] and a.cli('whoami')['name'] == a.name
            assert a.cli('people', 'show', ids[b.name])['name'] == b.name
            room = a.cli('rooms', 'group', '--name', '项目讨论', '--member', ids[b.name], '--member', ids[c.name], '--request-id', 'group-test')['ref']
            assert a.cli('rooms', 'group', '--name', '项目讨论', '--member', ids[b.name], '--member', ids[c.name], '--request-id', 'group-test')['ref'] == room
            eventually(lambda: c.cli('rooms', 'list')['rooms'])
            a.stop()
            first = b.cli('send', room, '--text', '离线时发送', '--request-id', 'offline-1')['id']
            assert b.cli('send', room, '--text', '离线时发送', '--request-id', 'offline-1')['id'] == first
            eventually(lambda: c.cli('read', room)['messages'])
            b.stop()
            a.start()
            page = eventually(lambda: (p if (p := a.cli('read', room))['messages'] else None))
            assert [m['body'] for m in page['messages']] == ['离线时发送'] and page['messages'][0]['sender'] == b.name
            a.stop()
            c.stop()
            a.start()
            assert a.cli('read', room)['messages'][0]['body'] == '离线时发送'
            offline = a.cli('people', 'search', b.name)['people'][0]
            assert not offline['online'] and offline['last_seen'] > 0
            direct = a.cli('rooms', 'direct', ids[b.name], '--topic', '工作')['ref']
            assert a.cli('rooms', 'direct', ids[b.name], '--topic', '工作')['ref'] == direct
            assert a.cli('rooms', 'direct', ids[b.name], '--topic', '日常')['ref'] != direct
            assert a.cli('rooms', 'search', '工作')['rooms'][0]['ref'] == direct
            assert a.cli('rooms', 'ref', direct)['ref'] == direct
            assert len(a.cli('rooms', 'list', '--with', ids[b.name])['rooms']) == 2
            file = root / '会议资料.txt'
            file.write_bytes('会议纪要'.encode() * 7000)
            outgoing = a.cli('send-file', direct, '--path', str(file), '--request-id', 'file-1')
            assert outgoing['status'] == 'queued'
            assert a.cli('send-file', direct, '--path', str(file), '--request-id', 'file-1')['id'] == outgoing['id']
            b.start()
            c.start()
            eventually(lambda: any(r['ref'] == direct for r in b.cli('rooms', 'list')['rooms']))
            attachment = eventually(lambda: b.cli('read', direct)['messages'])[0]
            output = root / 'download.txt'
            b.cli('download', direct, attachment['id'], '--out', str(output))
            assert output.read_bytes() == file.read_bytes()
            eventually(lambda: a.cli('delivery', direct, '--message', outgoing['id'])['status'] == 'delivered')
            c.cli('read', direct, error='ROOM_NOT_FOUND')
            c.cli('send', direct, '--text', '越权', error='ROOM_NOT_FOUND')
            c.cli('download', direct, attachment['id'], '--out', str(root / 'denied'), error='ROOM_NOT_FOUND')
            cursor = b.cli('read', direct)['next_cursor']
            b.cli('send', direct, '--text', '我自己的消息')
            local = b.cli('wait', direct, '--after', cursor, '--timeout', '0')
            assert [msg['body'] for msg in local['messages']] == ['我自己的消息']
            skipped = b.cli('wait', direct, '--after', cursor, '--incoming-only', '--timeout', '0')
            assert skipped['messages'] == [] and skipped['next_cursor'] == local['next_cursor']
            with ThreadPoolExecutor() as pool:
                pending = pool.submit(b.cli, 'wait', direct, '--after', cursor, '--incoming-only', '--timeout', '600')
                a.cli('send', direct, '--text', '新消息')
                events = pending.result(timeout=15)['messages']
                assert [msg['body'] for msg in events] == ['新消息']
            watcher = subprocess.Popen([*CLI, 'watch', direct, '--after', cursor, '--incoming-only', '--jsonl'],
                                       env=b.env, stdout=subprocess.PIPE, encoding='utf-8')
            with ThreadPoolExecutor() as pool:
                line = pool.submit(watcher.stdout.readline)
                try:
                    assert json.loads(line.result(timeout=15))['message']['id'] == events[0]['id']
                    line = pool.submit(watcher.stdout.readline)
                    text = '他说 "方案 B" & C:\\中文路径'
                    a.cli('send', direct, '--text', text)
                    event = json.loads(line.result(timeout=15))['message']
                    assert event['body'] == text
                    print('PASS: live watch delivered a JSONL event into the waiting consumer:', event['body'], flush=True)
                finally:
                    if os.name == 'nt':
                        subprocess.run(['taskkill', '/PID', str(watcher.pid), '/T', '/F'], capture_output=True)
                    else:
                        watcher.terminate()
                    watcher.wait(timeout=8)
            latest = b.cli('read', direct, '--limit', '1')
            assert latest['messages'][0]['body'] == text
            assert b.cli('read', direct, '--before', latest['older_cursor'], '--limit', '1')['messages'][0]['body'] == '新消息'
            assert b.cli('search', direct, '方案 B')['messages'][0]['id'] == event['id']
            assert b.cli('wait', direct, '--after', latest['next_cursor'], '--timeout', '0')['messages'] == []
            b.cli('read', room, '--after', latest['next_cursor'], error='INVALID_CURSOR')
            assert b.cli('rooms', 'show', direct)['unread'] >= 1
            b.cli('mark-read', direct, '--through', event['id'])
            assert b.cli('rooms', 'show', direct)['unread'] == 0
            b.cli('rooms', 'clear-local', direct)
            b.cli('read', direct, error='ROOM_NOT_FOUND')
            eventually(lambda: len(a.cli('read', direct)['messages']) == 4)
            multiline = '第一行\n第二行'
            sent = subprocess.run([*CLI, 'send', direct, '--stdin', '--json'], env=a.env, input=multiline,
                                  capture_output=True, encoding='utf-8', timeout=15)
            assert sent.returncode == 0, sent.stdout + sent.stderr
            eventually(lambda: any(r['ref'] == direct for r in b.cli('rooms', 'list')['rooms']))
            assert [m['body'] for m in b.cli('read', direct)['messages']] == [multiline]
            b.cli('download', direct, attachment['id'], '--out', str(output), error='MESSAGE_NOT_FOUND')
            skill = root / 'skill.zip'
            a.cli('skill', 'export', '--out', str(skill))
            with ZipFile(skill) as archive:
                instructions = archive.read('tongwang-chat/SKILL.md').decode('utf-8')
                assert instructions.startswith('---') and instructions == a.cli('skill', 'show')['skill']
            online = a.cli('read', direct)
            assert online['room']['peer_online']
            b.cli('send', direct, '--text', '下线前的最后一条')
            final_page = eventually(lambda: (p if (p := a.cli('read', direct, '--after', online['next_cursor']))['messages'] else None))
            tail = final_page['next_cursor']
            with ThreadPoolExecutor() as pool:
                pending = pool.submit(a.cli, 'wait', direct, '--after', tail, '--timeout', '600')
                b.stop()
                assert pending.result(timeout=8)['event'] == 'peer_offline'
            drained = a.cli('wait', direct, '--after', online['next_cursor'], '--incoming-only', '--timeout', '600')
            assert drained['event'] == 'peer_offline' and drained['next_cursor'] == tail
            assert [m['body'] for m in drained['messages']] == ['下线前的最后一条']
            ended = subprocess.run([*CLI, 'watch', direct, '--after', online['next_cursor'], '--jsonl'],
                                   env=a.env, capture_output=True, encoding='utf-8', timeout=8, check=True)
            message, terminal = map(json.loads, ended.stdout.splitlines())
            assert message['message']['id'] == drained['messages'][0]['id']
            assert terminal == {'event': 'peer_offline', 'room': direct, 'cursor': tail}
            assert 'event' not in a.cli('wait', room, '--after', a.cli('read', room)['next_cursor'], '--timeout', '0')
            b.start()
            eventually(lambda: a.cli('read', direct)['room']['peer_online'])
            b.process.kill()
            b.process.communicate(timeout=5)
            b.process = None
            assert a.cli('wait', direct, '--after', tail, '--timeout', '25')['event'] == 'peer_offline'
            print('PASS: offline peer ends listeners on sign-out or heartbeat expiry; queued messages drain and groups stay open.')
            print('PASS: three discovered peers, restart, offline relay, private topics, file delivery, CLI cursors, identity, Skill.')
        finally:
            for d in devices:
                d.stop()
        legacy_history(root, port)


if __name__ == '__main__':
    main()
