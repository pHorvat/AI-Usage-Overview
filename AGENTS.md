# Repository instructions

## Windows Registry

- Keep application features, installers, build scripts, tests, and development diagnostics free of Windows Registry access. This includes reading, writing, enumerating, exporting, or monitoring keys and values, including in test fixtures.
- Apply the same rule to access through child processes, scripts, native APIs, COM, WMI, and dependencies used for registry operations.
- Store app preferences in app-owned files. Leave system-managed settings, including startup at sign-in, under the user’s control in Windows Settings.
- If a proposed feature requires registry access, raise the constraint before implementing it.
