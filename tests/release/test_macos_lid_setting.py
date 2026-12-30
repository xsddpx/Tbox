import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


@unittest.skipUnless(sys.platform == 'darwin', 'Runs with the macOS Swift compiler')
class LidSettingTests(unittest.TestCase):
    def test_client_distinguishes_unreachable_service_from_refused_change(self):
        root = Path(__file__).resolve().parents[2]
        lid = root / 'src/Tbox.Desktop/Platform/macos/lid'
        with tempfile.TemporaryDirectory() as directory:
            binary = Path(directory) / 'lid-client-tests'
            subprocess.run([
                'swiftc', '-swift-version', '5',
                lid / 'LidSleepClient.swift', lid / 'LidSleepService.swift',
                root / 'tests/macos/LidSleepClientTests.swift', '-o', binary,
            ], check=True)
            subprocess.run([binary], check=True)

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
