"""Exercise the web controls against an isolated game and player profile."""
from contextlib import ExitStack
import http.client
import json
import re
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import patch

from app import LibraryWindow, LocalServer
from manager import DATA, GAME_EXE, Installation


class WebLibraryTests(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        game = self.root / "game"
        managed = game / DATA / "Managed"
        managed.mkdir(parents=True)
        (game / GAME_EXE).touch()
        (managed / "Assembly-CSharp.dll").touch()
        self.install = Installation(game, self.root / "profile")
        self.server = stack.enter_context(LocalServer(LibraryWindow(self.install)))
        thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        thread.start()
        stack.callback(thread.join)
        stack.callback(self.server.shutdown)

    def request(self, method, route, body=None, headers=None):
        connection = http.client.HTTPConnection(self.server.host_port, timeout=5)
        try:
            headers = headers or {}
            payload = json.dumps(body) if body is not None else None
            connection.request(method, route, body=payload, headers=headers)
            resp = connection.getresponse()
            data = resp.read()
            if "application/json" in resp.getheader("Content-Type", ""):
                data = json.loads(data)
            return resp.status, data
        finally:
            connection.close()

    def action(self, name, **kwargs):
        return self.request("POST", self.server.prefix + "api/action", dict(action=name, **kwargs),
                            {"Origin": self.server.origin, "Content-Type": "application/json"})

    def test_installation_actions_and_stale_view(self):
        base = self.server.prefix
        self.assertEqual(self.request("GET", base + "api/state")[1]["game"], str(self.install.game))
        with patch("manager.require_closed"):
            self.assertEqual(self.action("enable", key="hard-lords")[0], 200)
            entries = self.request("GET", base + "api/state")[1]["mods"]
            self.assertEqual(next(m for m in entries if m["key"] == "hard-lords")["status"], "Enabled")
            self.assertEqual(self.action("enable", key="hard-lords")[0], 400)
            self.assertEqual(self.action("disable", key="hard-lords")[0], 200)
        with patch.object(self.install, "launch") as launch:
            self.assertEqual(self.action("launch")[0], 200)
            launch.assert_called_once_with()

    def test_local_origin_and_static_routes(self):
        base = self.server.prefix
        self.assertEqual(self.request("GET", "/api/state")[0], 404)
        self.assertEqual(self.request("GET", base + "api/state", headers={"Host": "example.com"})[0], 404)
        self.assertEqual(self.request("GET", base + "../app.py")[0], 404)
        self.assertEqual(self.request("POST", base + "api/action", {"action":"launch"},
                                      {"Origin":"https://example.com", "Content-Type":"application/json"})[0], 403)
        for route in ("", "style.css", "library.js", "crest.svg", "assets/captain.jpg"):
            self.assertEqual(self.request("GET", base + route)[0], 200, route)

    def test_web_page_element_ids_are_unique(self):
        # A duplicate SVG symbol ID previously hid the search input from the first render.
        _, html = self.request("GET", self.server.prefix)
        ids = re.findall(rb' id="([^"]+)"', html)
        self.assertEqual(len(set(ids)), len(ids))

    def test_generator_uses_selected_layout_and_profile(self):
        target = self.install.profile / "Maps" / "Example.map"
        with patch("app.generate", return_value=(target, "Verified")) as generate:
            status, payload = self.action("generate", key="map-generator", preset="2v4", seed="147")
            self.assertEqual((status, payload), (200, {"map": str(target), "report": "Verified"}))
            generate.assert_called_once_with(self.install.game, target.parent, "2v4", 147)
        self.assertEqual(self.action("generate", key="map-generator", preset="2v4", seed="-7")[0], 400)

    def test_picker_and_folder_recovery(self):
        with patch("app.pick", return_value=""):
            self.assertEqual(self.action("import"), (200, {}))
            self.assertEqual(self.action("folder"), (200, {}))
        self.assertEqual(self.action("folder", path=str(self.root / "missing"))[0], 400)
        self.assertEqual(self.action("folder", path=str(self.install.game))[0], 200)
