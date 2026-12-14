# Roadmap: a general-purpose boss fighter

**Goal:** one model that can beat a boss whatever state the player is in: any gear, any HP, any buffs or debuffs,
with or without potions, in the boss's natural environment.

`PLAN.md` covers the next few weeks on the Eye of Cthulhu. This file is the long view. The model design for it is
explained in [ARCHITECTURE_V2.md](ARCHITECTURE_V2.md).

## Where we are

- One model (shared encoder + policy + world model) beats the Eye of Cthulhu cleanly, after 10 demos.
- One fixed setup (the Eye of Cthulhu loadout), random worlds, a 16×16 tile grid recorded but not yet used.
- The policy does the fighting. The world model plans movement, but barely tells moves apart yet.

## Four principles

Everything below follows from these.

### 1. Describe things by what they do, not what they're called

A model only generalizes as far as its inputs let it. "Gold Bow" tells it nothing about a bow it has never seen.
"Ranged, 15 damage, fires every 0.4 s, arrow speed 10, arcs down" does.

| Instead of | Describe |
|---|---|
| Loadout name | Max HP, defense, run speed, jump height, flight time, dash or not |
| Weapon name | Type (melee, ranged, magic), damage, fire rate, range, projectile speed, gravity |
| Boss name | Each part: position, speed, HP, contact damage |
| Boss attacks | Already done: every projectile and minion is a "threat" with a position and speed |
| Buff names | Their effect: damage over time, speed change, defense change, can't heal |

The threat list already works this way, which is why dodging can transfer between bosses.

### 2. Vary everything on purpose

The model only handles situations that look like its training. Don't record 30 identical fights. Change something
every time: gear, starting HP, debuffs, potions, biome, terrain. This is called domain randomization.

### 3. Learn from its own play, not only from demos

Imitation has a ceiling: the AI is at most as good as the demos, and only in situations someone showed it. Nobody can
play every combination of boss, gear, HP and place. Reinforcement learning (the AI plays, gets a score, improves)
removes that ceiling. The world model lets it practice in its imagination, which is fast and free.

### 4. Test on what it hasn't seen

Always hold something out of training: a setup, a biome, eventually a whole boss. Beating only what it trained on is
memorizing, not generalizing.

## Stages

Each stage is useful by itself and tells us whether the next one is worth it.

### Stage 1: Eye of Cthulhu, any setup, any place

**Goal:** the AI wins against the Eye with gear, HP and conditions it wasn't trained on.

**1a. Design the full state once** (in `DATA.md`, before any code). Changing the state later means re-recording, so
it's worth getting right up front.

| Group | Contents |
|---|---|
| Player | What we have today (position, speed, HP, flight, dash, grounded, immune, weapon ready) |
| Player stats | Max HP, defense, run speed, jump height, max flight time, has dash |
| Weapon | Type, damage, fire rate, range or projectile speed, projectile gravity |
| Healing | Healing potions left, how much one heals |
| Buffs and debuffs | A fixed list of about 20 that matter in boss fights, each as time left: On Fire, Poisoned, Bleeding, Confused, Slow, Darkness, Weak, Broken Armor, Cursed, Potion Sickness, Regeneration, Ironskin, Swiftness, Endurance, Wrath, Archery, Featherfall |
| Boss | What we have today, plus contact damage |
| Threats | What we have today (8 nearest) |
| Surroundings | The 16×16 tile grid |

**1b. New action: heal.** One button mapped to Quick Heal. No inventory handling needed.

**1c. Mod changes:** record all of the above, add a heal button to the AI's actions, give loadouts potions, and add a
**Random** loadout button that rolls gear and max HP within sensible limits.

**1d. Model changes:** feed in the new groups and the tile grid, add the heal output.

**1e. Data:** 30 or more fights, each with a different random loadout, start HP or place. Include some take-overs.

**Done when:** the AI wins with 3 setups it never trained on, in at least 4 of 5 fights each.

### Stage 2: a few single-body bosses

**Goal:** one model fights 2 or 3 bosses. Candidates: King Slime, the Brain of Cthulhu (single body once its creepers
are gone), Queen Bee.

- Add **boss identity** (a small learned vector per boss) alongside the boss's state, because the boss's AI numbers
  mean different things for each boss.
- Record about 20 to 30 varied fights per boss, in each boss's natural biome.
- **The key experiment:** train one model on all bosses, and one model per boss. Compare.
  - Shared is as good or better: sharing works, keep adding bosses.
  - Shared is worse: the model is too small or the state isn't general enough. Fix that first.
- The model will likely need to grow (from about 227,000 parameters).

**Done when:** the shared model beats every included boss as well as the per-boss models do.

### Stage 3: learning from its own play

**Goal:** the AI gets better than the demos.

- **Score (reward):** damage dealt, damage taken, win, death, potions wasted. Nothing boss-specific.
- **AI runs become training data** (already supported: `ai_*.csv` train the world model, not the policy).
- **Practice in imagination:** train the policy on fights the world model imagines, starting from real moments. Real
  fights keep the world model honest. This is the DreamerV3 idea.
- **The bottleneck is speed:** Terraria runs in real time, about one fight every 2 minutes. Options to look into:
  imagination-heavy training, running the game faster than real time, several game instances at once.

**Done when:** after self-training, it wins more often and takes fewer hits than the policy trained only on demos.

### Stage 4: multi-part bosses and unseen bosses

**Goal:** the Eater of Worlds, Skeletron, the Twins, and eventually a boss it never trained on.

- **The boss becomes a set of parts** (like threats are today): each part has a position, speed, HP and "is it
  vulnerable." Needed for bosses with segments, hands or several bodies.
- **Hold one whole boss out of training** and test on it. This is the real test of "general purpose."

**Done when:** it beats at least one boss it never trained on.

## Risks

| Risk | Why it matters | What we do |
|---|---|---|
| The state keeps changing | Every change throws away recorded data | Design it fully in Stage 1a |
| Not enough data | Variety needs many fights | Random loadouts, take-overs, AI runs, imagination |
| Training in real time is slow | Reinforcement learning needs thousands of fights | Imagination first, then speed-ups |
| Biome enemies crowd out the boss | Only 8 threat slots | Count threats again in Stage 2; maybe more slots |
| Hard-coded rules creep in | They don't transfer to other bosses | Keep the score and the state boss-agnostic |

## Decisions still open

- The exact buff list (start with the ~20 above, extend as bosses need).
- How wide the random loadouts go (one game stage, like pre-Hardmode only, or everything).
- Which second boss to start Stage 2 with.
