import importlib.util
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import yaml

spec = importlib.util.spec_from_file_location('local_ci', Path(__file__).parent / 'deploy/local_ci.py')
ci = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ci)

BASE = '''# Keep this comment and variable syntax.
services:
  lidarr:
    image: lscr.io/linuxserver/lidarr:nightly
    volumes:
      - ${DATA_PATH}/lidarr-data:/config
  plex:
    image: plexinc/pms-docker
networks:
  media-network:
    driver: bridge
'''
SETTINGS = {'root': '/opt/stacks/media/spotarr', 'network': 'media-network',
            'bind': '192.168.1.5', 'port': 8687, 'media': '/mnt/MediaServer'}
IMAGE = 'spotarr-server:' + 'a' * 40


class ComposeIsolationTests(unittest.TestCase):
    def test_install_update_and_remove_preserve_original_bytes_and_other_services(self):
        added = ci.compose_text(BASE, SETTINGS, IMAGE)
        updated = ci.compose_text(added, SETTINGS, 'spotarr-server:' + 'b' * 40)
        parsed = yaml.safe_load(updated)
        self.assertEqual(parsed['services']['lidarr'], yaml.safe_load(BASE)['services']['lidarr'])
        self.assertEqual(parsed['services']['spotarr']['ports'], ['192.168.1.5:8687:8686'])
        self.assertEqual(ci.compose_text(updated, SETTINGS), BASE)

    def test_existing_unmanaged_service_cannot_be_claimed(self):
        text = BASE.replace('  lidarr:', '  spotarr:\n    image: user-image\n  lidarr:')
        with self.assertRaisesRegex(RuntimeError, 'unmanaged'):
            ci.compose_text(text, SETTINGS, IMAGE)

    def test_malformed_markers_and_extra_services_block_removal(self):
        added = ci.compose_text(BASE, SETTINGS, IMAGE)
        for text in (added.replace(ci.END, ''), added.replace(ci.END, '  another:\n    image: keep\n' + ci.END)):
            with self.assertRaises(RuntimeError):
                ci.compose_text(text, SETTINGS)

    def test_cleanup_preserves_later_user_edits(self):
        added = ci.compose_text(BASE, SETTINGS, IMAGE).replace('plexinc/pms-docker', 'plexinc/pms-docker:new')
        self.assertEqual(ci.compose_text(added, SETTINGS), BASE.replace('plexinc/pms-docker', 'plexinc/pms-docker:new'))


class RecoveryTests(unittest.TestCase):
    def test_failed_start_restores_matching_config_and_image(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / 'config').mkdir()
            (root / 'config/settings').write_text('old state')
            stack = root / 'compose.yaml'
            stack.write_text(ci.compose_text(BASE, SETTINGS, IMAGE))
            settings = dict(SETTINGS, root=str(root), compose=str(stack))
            old = {'Config': {'Image': IMAGE}}

            def health(*args):
                if not (root / 'failed-health').exists():
                    (root / 'failed-health').touch()
                    (root / 'config/settings').write_text('new incompatible state')
                    raise RuntimeError('unhealthy')

            with patch.object(ci, 'existing_container', return_value=old), \
                 patch.object(ci, 'compose'), patch.object(ci, 'run'), \
                 patch.object(ci, 'update_compose') as update, \
                 patch.object(ci, 'wait_healthy', side_effect=health):
                with self.assertRaisesRegex(RuntimeError, 'unhealthy'):
                    ci.deploy(settings, 'spotarr-server:' + 'b' * 40)
            self.assertEqual((root / 'config/settings').read_text(), 'old state')
            failed = list(root.glob('failed-config-*'))
            self.assertEqual(len(failed), 1)
            self.assertEqual((failed[0] / 'settings').read_text(), 'new incompatible state')
            self.assertEqual(update.call_args.args[1], IMAGE)

    def test_snapshot_failure_restarts_existing_app_without_deployment(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / 'config').mkdir()
            stack = root / 'compose.yaml'
            stack.write_text(ci.compose_text(BASE, SETTINGS, IMAGE))
            settings = dict(SETTINGS, root=str(root), compose=str(stack))
            with patch.object(ci, 'existing_container', return_value={'Config': {'Image': IMAGE}}), \
                 patch.object(ci, 'compose') as compose, \
                 patch.object(ci, 'update_compose') as update, \
                 patch.object(ci.shutil, 'copytree', side_effect=OSError('disk full')):
                with self.assertRaisesRegex(OSError, 'disk full'):
                    ci.deploy(settings, 'spotarr-server:' + 'b' * 40)
                update.assert_not_called()
                self.assertEqual(compose.call_args.args[1:], ('start', 'spotarr'))


class RemovalTests(unittest.TestCase):
    def test_disable_does_not_kill_an_active_deployment(self):
        with tempfile.TemporaryDirectory() as directory:
            settings = dict(SETTINGS, root=directory)
            with patch.object(ci, 'existing_container', return_value={'State': {'Running': True}}), \
                 patch.object(ci, 'run') as run:
                ci.configure_scheduler(settings, False)
                self.assertTrue((Path(directory) / 'disabled').exists())
                self.assertEqual(run.call_args.args, ('docker', 'kill', '--signal=TERM', ci.SCHEDULER))
                self.assertFalse(any('rm' in call.args or 'stop' in call.args for call in run.call_args_list))

    def test_complete_removal_keeps_media_and_other_compose_services(self):
        with tempfile.TemporaryDirectory() as directory:
            parent = Path(directory)
            root = parent / 'spotarr'
            root.mkdir()
            (root / 'config').mkdir()
            (root / 'config/saved-settings').write_text('project data')
            media = parent / 'music'
            media.mkdir()
            (media / 'keep.flac').write_text('existing music')
            stack = parent / 'compose.yaml'
            stack.write_text(ci.compose_text(BASE, SETTINGS, IMAGE))
            settings = dict(SETTINGS, root=str(root), compose=str(stack), media=str(media))

            def update(settings):
                stack.write_text(ci.compose_text(stack.read_text(), settings))

            with patch.object(ci, 'configure_scheduler'), patch.object(ci, 'existing_container', return_value=None), \
                 patch.object(ci, 'run', return_value=SimpleNamespace(returncode=1)), \
                 patch.object(ci, 'retain_images'), patch.object(ci, 'update_compose', side_effect=update):
                ci.remove(settings, True)
            self.assertFalse(root.exists())
            self.assertEqual(stack.read_text(), BASE)
            self.assertEqual((media / 'keep.flac').read_text(), 'existing music')


if __name__ == '__main__':
    unittest.main()
