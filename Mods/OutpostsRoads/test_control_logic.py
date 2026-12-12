"""Data-only C# tests for funded stone supply and tower control gating."""

import os
from pathlib import Path
import subprocess
import tempfile
import unittest


HERE = Path(__file__).resolve().parent


class ForwardPadControlLogicTests(unittest.TestCase):
    def test_pure_csharp_supply_and_control_rules(self):
        csc = Path(os.environ.get("WINDIR", "C:/Windows")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")
        with tempfile.TemporaryDirectory(prefix="forward-pad-control-") as temp:
            exe = Path(temp) / "ForwardPadControlTests.exe"
            subprocess.run(
                [
                    str(csc),
                    "/nologo",
                    "/out:" + str(exe),
                    str(HERE / "ForwardPadControl.cs"),
                    str(HERE / "ForwardPadControlTests.cs"),
                ],
                check=True,
            )
            subprocess.run([str(exe)], check=True, timeout=30)


if __name__ == "__main__":
    unittest.main()
