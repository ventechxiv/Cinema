# Cinema — notes for Claude

- Read ROADMAP.md first: it is the source of truth for what is implemented/tested/verified. Keep
  statuses honest; never mark something verified without an in-game check by the user.
- Spec = the user's "Cinema — FFXIV Live Broadcasting & Entertainment Plugin" brief (phases 0–10).
  Neutral branding: no FC/community names in shipped defaults.
- Aetherphone (AGPL) and AlphaChannel (GPL): techniques only, never code (docs/RESEARCH.md).
- Verify every Dalamud/TerraFX/library API against installed assemblies before using it.
- After changing the companion, run the probe (TESTING.md) as well as the unit tests.
