"""Module entrypoint allowing `py -3 -B -m Tools.CrusaderGuiMcp`."""
from .server import main

if __name__ == "__main__":
    raise SystemExit(main())
