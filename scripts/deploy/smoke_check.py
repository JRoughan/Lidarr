"""Runs inside a network-isolated disposable container, never the real library."""
import hashlib
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import time
import urllib.request
import xml.etree.ElementTree as ET
import zipfile

config = Path('/config')
for attempt in range(90):
    try:
        urllib.request.urlopen('http://localhost:8686/ping', timeout=2).close()
        break
    except Exception:
        if attempt == 89:
            raise
        time.sleep(1)
key = ET.parse(config / 'config.xml').findtext('ApiKey')


def api(path, data=None):
    request = urllib.request.Request('http://localhost:8686/api/v1/' + path,
        headers={'X-Api-Key': key, 'Content-Type': 'application/json'},
        data=json.dumps(data).encode() if data is not None else None,
        method='PUT' if data is not None else 'GET')
    with urllib.request.urlopen(request, timeout=15) as response:
        body = response.read()
        return json.loads(body) if body else None


assert api('system/status')['packageUpdateMechanism'] == 'docker'
host = api('config/host')
assert host['updateAutomatically'] is False and host['updateMechanism'] == 'docker'
with sqlite3.connect('file:/config/lidarr.db?mode=ro', uri=True) as db:
    assert db.execute('PRAGMA integrity_check').fetchone()[0] == 'ok'
    assert db.execute('SELECT MAX(Version) FROM VersionInfo').fetchone()[0] == json.loads(Path('/opt/spotarr/schema.json').read_text())['upstream']
    assert db.execute('SELECT MAX(Version) FROM SpotarrSchema').fetchone()[0] == 1

mode = sys.argv[1]
if mode == 'persist':
    assert host['instanceName'] == 'Spotarr'
if mode == 'ready':
    print('PASS startup, schema integrity, Docker updater')
    sys.exit(0)
if mode == 'select':
    api('track/selection', {'albumId': 1, 'trackIds': [1]})
assert [t['id'] for t in api('track?albumId=1') if t['monitored']] == [1]
songs = api('spotarr/song')
assert len(songs) == 1 and songs[0]['title'] == 'First Song'
assert api('spotarr/download?albumId=1') == []
with sqlite3.connect('file:/config/lidarr.db?mode=ro', uri=True) as db:
    assert db.execute('SELECT COUNT(*) FROM Tracks').fetchone()[0] == 3
    assert db.execute('SELECT COUNT(*) FROM TrackFiles').fetchone()[0] == 0
    assert json.loads(db.execute('SELECT SpotarrSelectedRecordings FROM Albums WHERE Id=1').fetchone()[0]) == ['recording:recording-1']
snapshot = {'build': (config / '.spotarr-build').read_text(),
            'config': hashlib.sha256((config / 'config.xml').read_bytes()).hexdigest()}
if mode == 'select':
    (config / 'smoke-baseline.json').write_text(json.dumps(snapshot))
else:
    baseline = json.loads((config / 'smoke-baseline.json').read_text())
    assert baseline['config'] == snapshot['config']
    archives = list((config / 'Backups/spotarr').glob('before-*.zip'))
    assert len(archives) == (1 if baseline['build'] != snapshot['build'] else 0)
    if archives:
        with zipfile.ZipFile(archives[0]) as archive, tempfile.TemporaryDirectory() as temporary:
            assert archive.testzip() is None
            archive.extract('lidarr.db', temporary)
            with sqlite3.connect(Path(temporary) / 'lidarr.db') as saved:
                assert saved.execute('PRAGMA integrity_check').fetchone()[0] == 'ok'
                assert saved.execute('SELECT COUNT(*) FROM Tracks').fetchone()[0] == 3
                assert json.loads(saved.execute('SELECT SpotarrSelectedRecordings FROM Albums WHERE Id=1').fetchone()[0]) == ['recording:recording-1']
print('PASS', mode, 'song selection, persistence, config and upgrade backup')
