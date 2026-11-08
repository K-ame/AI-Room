# Contributing

Thanks for your interest in AI Room.

- Code is licensed under Apache-2.0 (see LICENSE). By submitting a contribution you agree it is licensed under the same terms (Apache-2.0, section 5). Assets (characters, rooms, icons) carry their own licenses; never add assets without a clear license.
- Read `docs/architecture.md` and `docs/spec/` first. The specs are normative; behavior changes start as a spec change, not a code change.
- Keep `AIRoom.Core` dependency-free (netstandard2.1, C# 9). The architectural rules are enforced by the `ARCH-*` tests.
- Run `dotnet build AIRoom.sln -c Release` and `dotnet run --project tests/AIRoom.Tests -c Release` before opening a pull request.
- Do not add third-party dependencies without a recorded design decision, and update `THIRD_PARTY_NOTICES.md` when one is approved.
- README translations: `README.md` is canonical. Update it first, then `README.zh-CN.md`, regenerate `README.zh-TW.md` with `python tools/convert-zh-tw.py`, and keep `README.ja.md` / `README.ko.md` in sync.
