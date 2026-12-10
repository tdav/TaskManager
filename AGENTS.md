# TaskManager

- Always build release artifacts with .NET Native AOT. The app project enables it for `dotnet publish`. Build each runtime identifier on its target operating system.
- Publish Windows x64 as a GUI `TaskManager.exe`. Package the single macOS Apple Silicon Native AOT executable as `TaskManager.app` with `scripts/package-macos.sh` so Finder opens it without Terminal. Use a tar archive to preserve executable permissions. Package the Linux x64 Native AOT output with its native libraries.
- Before publishing a GitHub release, verify the release tests and use Native AOT artifacts built from the exact revision being tagged. The Native AOT workflow builds all three platforms.
