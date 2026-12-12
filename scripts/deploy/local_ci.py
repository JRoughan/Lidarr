#!/usr/bin/env python3
"""Host-local CI for one Dockge service. No hosted runners, uploads, or registry."""
import argparse
import contextlib
import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

import yaml

BEGIN = '  # BEGIN SPOTARR MANAGED SERVICE\n'
END = '  # END SPOTARR MANAGED SERVICE\n'
LABEL = 'org.spotarr.installation'
BUILDER = 'spotarr-local-ci'
SCHEDULER = 'spotarr-ci-scheduler'
DEFAULT_ROOT = '/opt/stacks/media/spotarr'


def run(*args, capture=False, check=True, **kwargs):
    return subprocess.run([str(a) for a in args], text=True, check=check,
                          stdout=subprocess.PIPE if capture else None,
                          stderr=subprocess.PIPE if capture else None, **kwargs)


def atomic(path, content, mode=0o600):
    path = Path(path)
    temporary = path.with_name(path.name + '.tmp')
    with temporary.open('w', encoding='utf-8', newline='\n') as stream:
        stream.write(content)
        stream.flush()
        os.fsync(stream.fileno())
    temporary.chmod(mode)
    temporary.replace(path)


def save(path, data):
    atomic(path, json.dumps(data, indent=2) + '\n')


def read(path, default=None):
    return json.loads(path.read_text()) if path.exists() else (default or {})


def strip_service(text):
    if text.count(BEGIN) != text.count(END) or text.count(BEGIN) > 1:
        raise RuntimeError('Spotarr Compose markers are damaged; refusing to edit')
    if BEGIN not in text:
        return text
    start, end = text.index(BEGIN), text.index(END) + len(END)
    if end < start:
        raise RuntimeError('Invalid Compose marker order')
    block = yaml.safe_load('services:\n' + text[start:end])
    if set(block.get('services', {})) != {'spotarr'}:
        raise RuntimeError('Managed block contains another service; refusing to edit')
    return text[:start] + text[end:]


def service(settings, image):
    root = settings['root']
    if not re.fullmatch(r'spotarr-server:[0-9a-f]{40}', image):
        raise ValueError('Expected an immutable, local Spotarr image tag')
    return {
        'image': image, 'pull_policy': 'never', 'container_name': 'spotarr',
        'restart': 'unless-stopped', 'init': True, 'user': '1000:1000',
        'labels': {LABEL: root}, 'networks': [settings['network']],
        'ports': [f"{settings['bind']}:{settings['port']}:8686"],
        'environment': {'TZ': 'Pacific/Auckland'},
        'volumes': [f'{root}/config:/config', f"{settings['media']}:/MediaServer"],
        'tmpfs': ['/data'], 'stop_grace_period': '60s',
        'security_opt': ['no-new-privileges:true'],
        'logging': {'driver': 'json-file', 'options': {'max-size': '10m', 'max-file': '3'}},
    }


def compose_text(text, settings, image=None):
    original = yaml.safe_load(text)
    clean = strip_service(text)
    parsed = yaml.safe_load(clean)
    if 'spotarr' in parsed.get('services', {}):
        raise RuntimeError('An unmanaged Spotarr service already exists')
    if image:
        if settings['network'] not in parsed.get('networks', {}):
            raise RuntimeError('Requested stack network does not exist')
        snippet = yaml.safe_dump({'spotarr': service(settings, image)}, sort_keys=False)
        block = BEGIN + ''.join('  ' + line + '\n' for line in snippet.splitlines()) + END
        matches = list(re.finditer(r'^services:[ \t]*(?:#.*)?\n', clean, re.M))
        if len(matches) != 1:
            raise RuntimeError('Expected one top-level services section')
        index = matches[0].end()
        clean = clean[:index] + block + clean[index:]
    expected = original.copy()
    expected['services'] = {k: v for k, v in original['services'].items() if k != 'spotarr'}
    actual = yaml.safe_load(clean)
    actual['services'].pop('spotarr', None)
    if expected != actual:
        raise RuntimeError('Compose change would affect another service')
    return clean


def compose(settings, *args):
    stack = Path(settings['compose'])
    return run('docker', 'compose', '--project-directory', stack.parent, '-p', settings['project'],
               '-f', stack, *args)


def update_compose(settings, image=None):
    stack = Path(settings['compose'])
    before = stack.read_text()
    changed = compose_text(before, settings, image)
    with tempfile.NamedTemporaryFile(mode='w', suffix='.yaml', dir=stack.parent,
                                     prefix='.spotarr-check-', delete=False) as stream:
        stream.write(changed)
        temporary = Path(stream.name)
    try:
        run('docker', 'compose', '--project-directory', stack.parent, '-p', settings['project'],
            '-f', temporary, 'config', '--quiet')
        if stack.read_text() != before:
            raise RuntimeError('Compose was edited during deployment; refusing to overwrite')
        atomic(stack, changed, stack.stat().st_mode & 0o777)
    finally:
        temporary.unlink(missing_ok=True)


def existing_container(name, settings):
    result = run('docker', 'inspect', name, capture=True, check=False)
    if result.returncode:
        return None
    info = json.loads(result.stdout)[0]
    if info['Config'].get('Labels', {}).get(LABEL) != settings['root']:
        raise RuntimeError(f'{name} belongs to something else; refusing to modify it')
    return info


def wait_healthy(name, settings):
    for _ in range(90):
        info = existing_container(name, settings)
        if not info or not info['State']['Running']:
            raise RuntimeError(f'{name} did not stay running')
        health = info['State'].get('Health', {}).get('Status')
        if health == 'healthy':
            return
        if health == 'unhealthy':
            raise RuntimeError(f'{name} is unhealthy')
        time.sleep(2)
    raise RuntimeError(f'{name} did not become healthy within three minutes')


def smoke(settings, image, previous):
    root = Path(settings['root'])
    name = 'spotarr-ci-smoke'
    if existing_container(name, settings):
        run('docker', 'rm', '-f', '-v', name)
    with tempfile.TemporaryDirectory(prefix='smoke-', dir=root) as directory:
        mount = f'type=bind,source={directory},target=/config'

        def start(candidate):
            run('docker', 'run', '-d', '--name', name, '--network', 'none',
                '--label', f"{LABEL}={root}", '--mount', mount, '--tmpfs', '/data:uid=1000,gid=1000,mode=0755', candidate)
            run('docker', 'cp', root / 'bin/smoke_check.py', f'{name}:/tmp/check.py')
            run('docker', 'exec', name, 'python3', '/tmp/check.py', 'ready')

        def stop():
            run('docker', 'stop', '--timeout', '30', name)
            run('docker', 'rm', '-v', name)

        try:
            start(previous or image)
            stop()
            seed = (root / 'bin/smoke_seed.py').read_text()
            run('docker', 'run', '--rm', '-i', '--network', 'none', '--mount', mount,
                '--tmpfs', '/data:uid=1000,gid=1000,mode=0755', '--entrypoint', 'python3', previous or image, '-', input=seed)
            start(previous or image)
            run('docker', 'exec', name, 'python3', '/tmp/check.py', 'select')
            stop()
            start(image)
            run('docker', 'exec', name, 'python3', '/tmp/check.py', 'persist')
            run('docker', 'restart', '--timeout', '30', name)
            run('docker', 'exec', name, 'python3', '/tmp/check.py', 'persist')
            run('docker', 'exec', name, 'python3', '/tmp/check.py', 'delete')
            stop()
        finally:
            if existing_container(name, settings):
                run('docker', 'rm', '-f', '-v', name)


def verify_config(path):
    import sqlite3
    for database in path.glob('*.db'):
        with sqlite3.connect(f'file:{database}?mode=ro', uri=True) as connection:
            if connection.execute('PRAGMA integrity_check').fetchone()[0] != 'ok':
                raise RuntimeError(f'Config snapshot failed integrity check: {database.name}')


def deploy(settings, image):
    root = Path(settings['root'])
    old = existing_container('spotarr', settings)
    old_service = yaml.safe_load(Path(settings['compose']).read_text())['services'].get('spotarr')
    if old and (not old_service or old['Config']['Image'] != old_service['image']):
        raise RuntimeError('Running image and Compose disagree; resolve before upgrading')
    snapshot = root / 'rollback'
    if old:
        compose(settings, 'stop', 'spotarr')
        try:
            if snapshot.exists():
                shutil.rmtree(snapshot)
            shutil.copytree(root / 'config', snapshot, symlinks=True)
            verify_config(snapshot)
            save(root / 'rollback.json', {'image': old['Config']['Image']})
        except Exception:
            compose(settings, 'start', 'spotarr')
            raise
    try:
        update_compose(settings, image)
        compose(settings, 'up', '-d', '--no-deps', '--pull', 'never', 'spotarr')
        wait_healthy('spotarr', settings)
    except Exception:
        if existing_container('spotarr', settings):
            run('docker', 'stop', '--timeout', '60', 'spotarr', check=False)
            run('docker', 'rm', '-v', 'spotarr')
        if old:
            failed = root / ('failed-config-' + str(time.time_ns()))
            (root / 'config').rename(failed)
            shutil.copytree(snapshot, root / 'config', symlinks=True)
            update_compose(settings, old['Config']['Image'])
            compose(settings, 'up', '-d', '--no-deps', '--pull', 'never', 'spotarr')
            wait_healthy('spotarr', settings)
        else:
            update_compose(settings)
        raise


def docker_environment(settings):
    root = Path(settings['root'])
    private = root / 'docker-config'
    (private / 'buildx/instances').mkdir(parents=True, exist_ok=True)
    # Migrate only our builder metadata from installations predating the scheduler.
    previous = Path.home() / '.docker/buildx'
    instance = previous / 'instances' / BUILDER
    target = private / 'buildx/instances' / BUILDER
    if settings.get('builderCreated') and not target.exists() and instance.exists():
        if read(instance).get('Name') != BUILDER:
            raise RuntimeError('Unexpected builder metadata')
        shutil.copy2(instance, target)
        instance.unlink()
        (previous / 'activity' / BUILDER).unlink(missing_ok=True)
    os.environ['DOCKER_CONFIG'] = str(private)


def configure_scheduler(settings, enabled):
    root = Path(settings['root'])
    existing = existing_container(SCHEDULER, settings)
    if not enabled:
        (root / 'disabled').touch()
        if existing:
            run('docker', 'update', '--restart=no', SCHEDULER)
            if existing['State']['Running']:
                # The scheduler lets an active deployment finish before exiting.
                run('docker', 'kill', '--signal=TERM', SCHEDULER)
        return
    builder(settings)
    try:
        run('docker', 'buildx', 'build', '--builder', BUILDER, '--load',
            '--label', f'{LABEL}={root}', '--tag', SCHEDULER + ':local',
            '-f', root / 'bin/Dockerfile.scheduler', root / 'bin')
    finally:
        run('docker', 'buildx', 'stop', BUILDER, check=False, capture=True)
    if existing:
        run('docker', 'stop', '--timeout', '30', SCHEDULER)
        run('docker', 'rm', '-v', SCHEDULER)
    (root / 'disabled').unlink(missing_ok=True)
    socket_group = Path('/var/run/docker.sock').stat().st_gid
    stack_dir = Path(settings['compose']).parent
    run('docker', 'run', '-d', '--name', SCHEDULER, '--restart', 'unless-stopped',
        '--user', '1000:1000', '--group-add', str(socket_group), '--memory', '512m',
        '--label', f'{LABEL}={root}', '--log-opt', 'max-size=5m', '--log-opt', 'max-file=2',
        '--mount', f'type=bind,source={stack_dir},target={stack_dir}',
        '--mount', 'type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock',
        '--tmpfs', '/tmp', '-e', 'HOME=/tmp', '-e', f'DOCKER_CONFIG={root}/docker-config',
        '-e', 'DOCKER_HOST=unix:///var/run/docker.sock', SCHEDULER + ':local',
        'python3', root / 'bin/scheduler.py')


def builder(settings):
    root = Path(settings['root'])
    if not settings.get('builderCreated'):
        if run('docker', 'buildx', 'inspect', BUILDER, capture=True, check=False).returncode == 0:
            raise RuntimeError('Builder name already in use; refusing to claim it')
        settings['builderImagePreexisting'] = run('docker', 'image', 'inspect',
            'moby/buildkit:buildx-stable-1', capture=True, check=False).returncode == 0
        run('docker', 'buildx', 'create', '--name', BUILDER, '--driver', 'docker-container',
            '--driver-opt', 'memory=3g', '--driver-opt', 'memory-swap=4g',
            '--buildkitd-config', root / 'bin/buildkitd.toml')
        settings['builderCreated'] = True
        save(root / 'install.json', settings)


def retain_images(settings, keep):
    images = run('docker', 'image', 'ls', '--filter', f"label={LABEL}={settings['root']}",
                 '--format', '{{.Repository}}:{{.Tag}}', capture=True).stdout.splitlines()
    for image in images:
        if image not in keep and re.fullmatch(r'spotarr-server:[0-9a-f]{40}', image):
            run('docker', 'image', 'rm', image, check=False)


def check(settings, retry=False):
    root = Path(settings['root'])
    state = read(root / 'state.json')
    remote = run('git', 'ls-remote', '--exit-code', settings['repository'],
                 'refs/heads/' + settings['branch'], capture=True).stdout.split()[0]
    if not re.fullmatch('[0-9a-f]{40}', remote):
        raise RuntimeError('Invalid source commit')
    if remote == state.get('deployed') or (not retry and remote == state.get('failed')):
        return
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')
    logfile = root / 'logs' / (stamp + '-' + remote[:12] + '.log')
    state.update(checking=remote, started=stamp, log=str(logfile))
    save(root / 'state.json', state)
    try:
        with logfile.open('w', buffering=1) as log:
            # Subprocesses and Python exceptions share a bounded, server-local log.
            with contextlib.redirect_stdout(log), contextlib.redirect_stderr(log):
                saved_out, saved_err = os.dup(1), os.dup(2)
                try:
                    os.dup2(log.fileno(), 1)
                    os.dup2(log.fileno(), 2)
                    if shutil.disk_usage(root).free < 6 * 1024**3:
                        raise RuntimeError('At least 6 GiB free disk is required before building')
                    source = root / 'source'
                    if not (source / '.git').exists():
                        run('git', 'init', source)
                        run('git', '-C', source, 'remote', 'add', 'origin', settings['repository'])
                    run('git', '-C', source, 'fetch', '--depth=1', 'origin', remote)
                    run('git', '-C', source, 'checkout', '--force', '--detach', remote)
                    builder(settings)
                    image = 'spotarr-server:' + remote
                    build = ['docker', 'buildx', 'build', '--builder', BUILDER, '--progress', 'plain']
                    run(*build, '--target', 'validation', '--output', 'type=cacheonly', source)
                    run(*build, '--target', 'runtime', '--load', '--tag', image,
                        '--label', f'{LABEL}={root}', '--label', f'org.opencontainers.image.revision={remote}', source)
                    smoke(settings, image, state.get('image'))
                    deploy(settings, image)
                    previous = state.get('image')
                    state.update(deployed=remote, image=image, previous=previous, failed=None,
                                 completed=datetime.datetime.now(datetime.timezone.utc).isoformat(), error=None)
                    save(root / 'state.json', state)
                    retain_images(settings, {image, previous})
                    print('PASS: tests, build, isolated upgrade/restart, deployment health', flush=True)
                finally:
                    os.dup2(saved_out, 1)
                    os.dup2(saved_err, 2)
                    os.close(saved_out)
                    os.close(saved_err)
    except Exception as error:
        state.update(failed=remote, error=str(error))
        save(root / 'state.json', state)
        raise
    finally:
        if settings.get('builderCreated'):
            run('docker', 'buildx', 'stop', BUILDER, check=False, capture=True)
        for old_log in sorted((root / 'logs').glob('*.log'))[:-5]:
            old_log.unlink()


def install(args, root):
    if root.exists() and any(root.iterdir()):
        raise RuntimeError('Install directory is not empty; refusing to overwrite it')
    root.mkdir(parents=True, exist_ok=True, mode=0o750)
    for name in ('bin', 'config', 'logs'):
        (root / name).mkdir(mode=0o700)
    settings = dict(root=str(root), compose=str(Path(args.compose).resolve()), project='media',
                    repository='https://github.com/JRoughan/Lidarr.git', branch='codex/single-songs',
                    media=args.media, network='media-network', bind=args.bind, port=8687)
    # Validate before adding anything to the stack or its schedule.
    compose_text(Path(settings['compose']).read_text(), settings, 'spotarr-server:' + '0' * 40)
    existing_container('spotarr', settings)
    save(root / 'install.json', settings)
    for name in ('local_ci.py', 'smoke_check.py', 'smoke_seed.py', 'buildkitd.toml', 'Dockerfile.scheduler', 'scheduler.py'):
        shutil.copy2(Path(__file__).parent / name, root / 'bin' / name)
    shutil.copy2(settings['compose'], root / 'compose-before-install.yaml')
    print(f'Installed under {root}. Run check, then enable after the first successful deployment.')


def remove(settings, purge):
    root = Path(settings['root'])
    # Validate before stopping anything and retain all unrelated Compose entries.
    compose_text(Path(settings['compose']).read_text(), settings)
    configure_scheduler(settings, False)
    for name in ('spotarr', 'spotarr-ci-smoke', SCHEDULER):
        if existing_container(name, settings):
            run('docker', 'stop', '--timeout', '60', name)
            run('docker', 'rm', '-v', name)
    update_compose(settings)
    retain_images(settings, set())
    scheduler_image = run('docker', 'image', 'inspect', SCHEDULER + ':local', capture=True, check=False)
    if scheduler_image.returncode == 0:
        if json.loads(scheduler_image.stdout)[0]['Config'].get('Labels', {}).get(LABEL) != str(root):
            raise RuntimeError('Scheduler image belongs to something else')
        run('docker', 'image', 'rm', SCHEDULER + ':local')
    if settings.get('builderCreated'):
        run('docker', 'buildx', 'rm', BUILDER)
        if not settings.get('builderImagePreexisting'):
            run('docker', 'image', 'rm', 'moby/buildkit:buildx-stable-1', check=False)
    # Media is an external mount and is never traversed or deleted.
    keep = {'config', 'rollback', 'rollback.json', 'install.json', 'bin', 'ci.lock'}
    for path in root.iterdir():
        if not purge and (path.name in keep or path.name.startswith('failed-config-')):
            continue
        if path.is_dir() and not path.is_symlink():
            shutil.rmtree(path)
        else:
            path.unlink()
    settings['builderCreated'] = False
    if purge:
        root.rmdir()
    else:
        save(root / 'install.json', settings)
    print('Removed Spotarr from the stack, schedule, images and build cache.' +
          (' Saved settings deleted.' if purge else f' Saved settings retained at {root}; use remove --purge-config to erase them.'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['install', 'check', 'enable', 'disable', 'status', 'remove'])
    parser.add_argument('--root', default=DEFAULT_ROOT)
    parser.add_argument('--compose', default='/opt/stacks/media/compose.yaml')
    parser.add_argument('--media', default='/mnt/MediaServer')
    parser.add_argument('--bind', default='192.168.1.5')
    parser.add_argument('--retry', action='store_true')
    parser.add_argument('--purge-config', action='store_true')
    args = parser.parse_args()
    root = Path(args.root).resolve()
    if str(root) != DEFAULT_ROOT or Path(args.root).is_symlink():
        raise RuntimeError('This installer is scoped to /opt/stacks/media/spotarr')
    if args.action == 'install':
        install(args, root)
        return
    settings = read(root / 'install.json')
    if settings.get('root') != str(root):
        raise RuntimeError('Missing or mismatched installation record')
    if args.action == 'status':
        print(json.dumps(read(root / 'state.json'), indent=2))
        return
    docker_environment(settings)
    if args.action == 'disable':
        # Disabling future checks must remain possible while a build is in flight.
        configure_scheduler(settings, False)
        return
    import fcntl
    with (root / 'ci.lock').open('a') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            if args.action == 'check':
                return
            raise RuntimeError('A deployment is active; try again when it finishes') from None
        if args.action == 'enable':
            if not read(root / 'state.json').get('deployed'):
                raise RuntimeError('Complete the first deployment before enabling the schedule')
            configure_scheduler(settings, True)
        elif args.action == 'remove':
            remove(settings, args.purge_config)
        else:
            try:
                check(settings, args.retry)
            except Exception as error:
                state = read(root / 'state.json')
                state['error'] = str(error)
                save(root / 'state.json', state)
                raise


if __name__ == '__main__':
    main()
