# TaskManager

- Always build release artifacts with .NET Native AOT. The app project enables it for `dotnet publish`. Build each runtime identifier on its target operating system.
- Publish Windows x64 as `TaskManager.exe` and macOS Apple Silicon as a single `TaskManager` executable. Use a tar archive for macOS distribution to preserve executable permissions. Package the Linux x64 Native AOT output with its native libraries.
- Before publishing a GitHub release, verify the release tests and use Native AOT artifacts built from the exact revision being tagged. The Native AOT workflow builds all three platforms.
