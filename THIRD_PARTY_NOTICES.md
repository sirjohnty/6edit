# Third-party notices and references

The ASAV format parameters used by 6edit were published by [GTA 6 Save to Anything](https://github.com/Noamb15/gta6-save-to-anything), which credits alfizari for GTA VI save-format research. Its MIT notice is retained in [gta6-save-to-anything.txt](src/SixEdit.Desktop/Notices/gta6-save-to-anything.txt) and included in release output.

Save-format and Xbox cloud protocol research also used [Save Garage](https://github.com/NotHGM/save-garage), including its engine and Xbox cloud modules at commit `d0767100bb1b1a8817f36f81c9ddcfd7abe74407`. That repository is licensed under GPL-3.0. 6edit's implementation is written in C# and PowerShell; no Save Garage executable, Python runtime or Xbox app library is redistributed. The cloud container deletion endpoint is documented in [Xodus's Connected Storage notes](https://github.com/xodus-gaming/xodus/blob/main/docs/xbox/titlestorage.md).

NuGet dependency versions are recorded in the project files and `packages.lock.json` files. Dependency notices and license files included by their packages must be retained when distributing the application.
