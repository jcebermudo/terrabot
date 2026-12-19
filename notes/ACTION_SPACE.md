# Action space (v1.0)

The policy controls movement only. Combat and healing are handled by the deterministic controller.

- **Output:** one `Categorical(9)` head on the Actor MLP. A single joint head rules out the contradictory `Jump + Drop` pair and models diagonal dodges directly.
- **Cadence:** 20 Hz. One decision is held for 3 game ticks (Terraria runs at 60 ticks per second). It is applied inside `ModPlayer.SetControls()` and works the same in human demos, takeover, PPO and inference.
- **Observation companion:** the fixed features must include `prev_jump_held` (`!player.releaseJump`, binary). Without it the network cannot tell when a mid-air double jump will trigger.
- **V1 loadout limits:** no grappling hooks, dashes, mounts, Featherfall Potion, or wing mechanics that depend on hovering or up-boost.

| ID | Label | `controlLeft` | `controlRight` | `controlJump` | `controlDown` | Typical use against a boss |
| --- | --- | --- | --- | --- | --- | --- |
| 0 | Idle | false | false | false | false | Neutral fall, short-hop release, double-jump reset tick |
| 1 | Left | true | false | false | false | Run or strafe left, drift left in the air |
| 2 | Right | false | true | false | false | Run or strafe right, drift right in the air |
| 3 | Jump | false | false | true | false | Vertical jump, double jump, straight-up wing ascent |
| 4 | Left + Jump | true | false | true | false | Arc up-left over the boss or onto an upper platform |
| 5 | Right + Jump | false | true | true | false | Arc up-right over the boss or onto an upper platform |
| 6 | Drop | false | false | false | true | Fall through the current or next platform |
| 7 | Left + Drop | true | false | false | true | Fast dive down-left through platforms |
| 8 | Right + Drop | false | true | false | true | Fast dive down-right through platforms |
