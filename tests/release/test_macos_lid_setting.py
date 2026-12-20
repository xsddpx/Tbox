import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


@unittest.skipUnless(sys.platform == 'darwin', 'Runs with the macOS Swift compiler')
class LidSettingTests(unittest.TestCase):
    def test_sleep_setting_ownership_and_verified_restore(self):
        root = Path(__file__).resolve().parents[2]
        with tempfile.TemporaryDirectory() as directory:
            binary = Path(directory) / 'lid-setting-tests'
            subprocess.run([
                'swiftc', '-swift-version', '5',
                root / 'src/Tbox.Desktop/Platform/macos/lid/LidSleepSetting.swift',
                root / 'tests/macos/LidSleepSettingTests.swift', '-o', binary,
            ], check=True)
            subprocess.run([binary, Path(directory) / 'marker'], check=True)
