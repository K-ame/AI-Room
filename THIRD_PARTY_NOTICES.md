# Third-party notices

Keep this file in sync with every dependency that ships with, or is required to build, AI Room.
Add a row in the same pull request that introduces the dependency.

| Component | Version | License | Used by | Notes |
| --- | --- | --- | --- | --- |
| .NET BCL (Microsoft.NETCore.App, System.IO.Compression) | 10.0 / netstandard2.1 | MIT | Host, Mcp, Packaging, Tests | Runtime only; no NuGet packages are used in M1 |

## Planned (not yet used)

| Component | License | Planned for | Notes |
| --- | --- | --- | --- |
| UniVRM / VRM spec | MIT | Unity layer (M2) | Per-model licenses are separate |
| Unity packages (AI Navigation, Animation Rigging) | Unity Companion License | Unity layer (M2) | Reference through the Package Manager; do not copy into this repository, do not modify |
| Steamworks.NET | MIT | Platform assembly (deferred) | Optional; the GitHub build must not depend on it |

## Never use (license conflicts with commercial distribution)

- SMPL / AMASS and models trained on them (non-commercial research licenses)
- Any GPL / AGPL component linked into the shipped binaries
