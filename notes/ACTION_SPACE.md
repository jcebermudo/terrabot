# Action space

The policy controls movement only. The combat controller handles combat and healing.

- **Output:** one `Categorical(9)` head. A joint head rules out `Jump + Drop` and treats diagonal dodges as single choices.
- **Cadence:** 20 Hz. Each decision is held for 3 game ticks (the game runs at 60 ticks per second) and applied in `ModPlayer.SetControls()`, the same way in demos, takeover, PPO and inference. Human key presses are snapped to these actions by the rules in `DATA_PIPELINE.md`.
- **Needs `prev_jump_held`:** a double jump triggers only on a fresh Jump press, so the observation must say whether Jump was held last tick (`!player.releaseJump`).
- **Loadout limits:** no grappling hooks, dashes, mounts, Featherfall Potion, or wings that rely on hovering or up-boost. Loadouts are in `COMBAT_CONTROLLER.md`.

| ID | Label | `controlLeft` | `controlRight` | `controlJump` | `controlDown` | Typical use against a boss |
| --- | --- | --- | --- | --- | --- | --- |
| 0 | Idle | false | false | false | false | Neutral fall, short-hop release, double-jump reset tick |
| 1 | Left | true | false | false | false | Run or strafe left, drift left in the air |
| 2 | Right | false | true | false | false | Run or strafe right, drift right in the air |
| 3 | Jump | false | false | true | false | Vertical jump, double jump, straight-up wing ascent |
| 4 | Left + Jump | true | false | true | false | Arc up-left over the boss or onto an upper platform |
| 5 | Right + Jump | false | true | true | false | Arc up-right over the boss or onto an upper platform |
| 6 | Drop | false | false | false | true | Fall through the current or next platform |
| 7 | Left + Drop | true | false | false | true | Drop down-left through platforms |
| 8 | Right + Drop | false | true | false | true | Drop down-right through platforms |
