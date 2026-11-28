import unittest

from upstream_status import target_for_release


class UpstreamTests(unittest.TestCase):
    def setUp(self):
        self.manifest = {"branch": "develop", "stopAtStableMajor": 4, "baseCommit": "abc"}

    def test_tracks_develop_before_major_release(self):
        target = target_for_release(self.manifest, {"tag_name": "v3.1.6.5079"})
        self.assertEqual(target["ref"], "refs/heads/develop")
        self.assertFalse(target["stopNightlyAfterSuccessfulIntegration"])

    def test_prereleases_do_not_end_nightly_tracking(self):
        for release in [{"tag_name": "v4.0.0.1", "prerelease": True},
                        {"tag_name": "v4.0.0", "draft": True},
                        {"tag_name": "v4.0.0-beta.1"}]:
            self.assertEqual(target_for_release(self.manifest, release)["channel"], "nightly")

    def test_stable_major_switches_to_exact_release_tag(self):
        target = target_for_release(self.manifest, {"tag_name": "v4.0.0.123"})
        self.assertEqual(target["ref"], "refs/tags/v4.0.0.123")
        self.assertTrue(target["stopNightlyAfterSuccessfulIntegration"])


if __name__ == "__main__":
    unittest.main()
