# The new model, explained

This is the design for the general-purpose boss fighter in [ROADMAP.md](ROADMAP.md). It builds on today's model
([ARCHITECTURE.md](ARCHITECTURE.md)), so read that first if you haven't. This file teaches the new design one idea at a
time, each building on the last.

**Short version:** keep the JEPA world model. Feed it a richer, more flexible description of the fight. Teach it a real
goal (reward and value) so it knows what "good" means beyond half a second. Then let it practice in its own imagination.

---

## Lesson 1: what today's model can't do

Today's model beats the Eye of Cthulhu, but three things stop it from becoming general:

| Problem | Why it happens |
|---|---|
| **It has no real goal** | The policy copies you. The planner follows a hand-written rule (boss hit good, getting hit bad) that looks only half a second ahead |
| **Its input is fixed** | Exactly 59 numbers: one boss, 8 threats, no gear, no buffs. A boss with 3 parts, or a different weapon, doesn't fit |
| **It can't beat its teacher** | It only learns from demos, so it's at most as good as the demos, and only in situations someone showed it |

The new design fixes each one. Lessons 2–4 explain how.

---

## Lesson 2: JEPA, the part that stays

JEPA (Joint-Embedding Predictive Architecture) is how the model learns how the game works. It has two pieces:

- **The encoder** squeezes a moment of the fight into `z`, a short list of numbers, the model's "summary" of what's going
  on.
- **The predictor** imagines the future: given `z` and an action, it guesses the next `z`.

It learns by comparing its guess with what really happened:

```
moment t ──encoder──► z_t ──predictor(+ action)──► guess of z_t+1
                                                         │ compare
moment t+1 ─encoder──────────────────────────────► real z_t+1
```

**Why predict the summary and not the raw game?** The raw game has lots of detail that doesn't matter (exact pixel
positions, animation frames). Predicting the summary lets the model focus on what matters: where things are heading,
who's about to get hit.

**One trap, and the guard against it:** the easiest way to "predict perfectly" is to make `z` the same for every
moment. Then the guess is always right, and useless. That's called **collapse**. VICReg, an extra training rule,
prevents it by forcing `z` to vary across moments.

All of this is unchanged in the new design. JEPA is the model's **imagination**. What it was missing is **judgment**.

---

## Lesson 3: giving the model a goal

Imagination tells you what *will* happen. Judgment tells you whether that's *good*. The new design adds judgment as three
small heads (outputs) that read `z`.

### Reward: "how good was this step?"

First, we write down what we want, **once, for every boss**:

| Event | Reward |
|---|---|
| Damage dealt to the boss (as a fraction of its max HP) | + |
| Damage taken (as a fraction of your max HP) | − |
| Boss killed | big + |
| You died | big − |
| Potion used at high HP (wasted) | small − |

The game gives us these numbers in every recording. The **reward head** learns to predict them from `z`. Then, in
imagination, the model can score moments that never happened.

**Why learn it instead of computing it?** In imagination there is no game to ask. The model only has `z`, so it must
be able to read the reward from `z` itself.

### Value: "how good is it to be here?"

Reward is about one step. **Value** is about everything that comes after: the total reward from this moment until the
fight ends.

Example: standing under the boss right before it charges. The next step's reward is fine (nothing happened yet), but
the value is bad (you're about to get hit). Value is what lets the model see past the next half second.

The value head learns with a classic trick called **temporal difference** (TD) learning:

> value here ≈ reward of this step + value of the next moment

It never has to see a whole fight at once. It just makes each moment's estimate agree with the next one. Over many
fights, the estimates chain together all the way to the end.

### Done: "does the fight end here?"

A small head that predicts whether this moment ends the fight (a win or a death). Without it, an imagined fight would go
on forever after the boss dies or you die, and the value would be nonsense.

### The goal, put together

```
score of an imagined plan = reward(step 1) + reward(step 2) + ... + reward(step 8) + value(where you end up)
```

The first part is the next half second, in detail. The last part is everything after, in one number. That's the goal,
and it's the same for every boss.

---

## Lesson 4: describing any fight (tokens)

Today the input is a fixed list of 59 numbers. That breaks as soon as something doesn't fit: a boss with 3 parts, 12
threats, a new buff.

The new input is a **set of tokens**. A token is a small list of numbers describing **one thing** in the fight:

| Token | Describes | How many |
|---|---|---|
| Player | Speed, HP, flight, double jump, grounded, immune, potion sickness | 1 |
| Stats | Max HP, defense, run speed, max flight time, dash, life regen, and the weapon: kind (melee, ranged, magic), damage, fire rate, projectile speed, knockback | 1 |
| Buff | One active buff or debuff: which one (a learned vector per buff), time left | Up to 22 |
| Boss part | Position and speed relative to you, HP, contact damage, can be hit, in line of sight | Up to 16 |
| Threat | One projectile or minion: position and speed relative to you, damage | Up to 16 |
| Tile patch | A 4×4 square of the 16×16 tile grid (one-hot codes) | 16 |
| Context | Which boss, which biome | 1 |

Empty slots (no 5th buff, no 2nd boss part) are **masked**: attention ignores them.

**One weapon, potions a given.** Every loadout has one weapon and healing potions, so there's no item token: the
weapon's numbers sit in the stats token, and healing is a single button (Quick Heal). The mod still records the whole
hotbar, so `clean.py` reads the weapon from it.

The exact recorded columns are in [DATA.md](DATA.md), "Full state." The mod records raw facts, and `clean.py` turns them
into tokens. That way the token design can change without re-recording.

**Deliberate limitations:** one weapon, and no ammo or mana. Loadouts give infinite ammo and make spells cost no mana, so the model never has to
manage either.

Each kind of token goes through its own small input layer, so they all end up the same size. Then a **transformer**
reads them all together.

**What's a transformer?** A network built around **attention**: every token looks at every other token and decides
which ones matter to it. The player token "pays attention" to the threat about to hit it and ignores the one flying
away. Today's model already uses attention for threats; the transformer uses it for everything.

**Why this generalizes:**
- **Any number of things.** Three boss parts or one, two threats or twenty: it's just more or fewer tokens.
- **Described by what they do.** A weapon is "ranged, 15 damage, fires every 0.4 s," not "Gold Bow." A new bow with
  similar numbers looks familiar.
- **New kinds of things fit in.** Adding a new token type later doesn't break the others.

The transformer's output becomes `z`, and everything from Lessons 2 and 3 works on it unchanged.

---

## The full picture

```
 tokens: player │ stats │ buffs… │ boss parts… │ threats… │ tile patches… │ context
                         │
                         ▼
             transformer encoder ──────────────────────► z
                                                         │
   ┌──────────────┬──────────────┬───────────┬───────────┼───────────┬──────────────┐
   ▼              ▼              ▼           ▼           ▼           ▼              ▼
 Policy        Predictor      Reward      Value        Done       Readouts        IDM
 "what to do"  "what happens  "how good   "how good   "does it   HP, hits        "which action
 move, jump,    next"          was this    is it to    end here"  (helpers)       caused this"
 attack, aim,   (JEPA)         step"       be here"                               (helper;
 heal           (z + action)   (z + action)                                       may be dropped)
 └──── acting ──┘ └─ imagination ┘ └──────── judgment ────────┘ └──── helpers that sharpen z ────┘
```

| Part | Job | New? |
|---|---|---|
| Encoder | Tokens → `z` | Upgraded (transformer over tokens) |
| Predictor | Next `z` from `z` + action | Same (JEPA) |
| Policy | What to do | Same, plus **heal** |
| Reward | How good one step was | **New** |
| Value | How good the future from here is | **New** |
| Done | Whether the fight ends here | **New** |
| Readouts | HP and hits, read from `z` | Same |
| IDM | Which action caused a change | Same |

---

## Lesson 5: how it learns, in three phases

### Phase 1: learn from recordings

Everything trains on recorded fights, like today:

| Part | Learns from |
|---|---|
| Encoder + predictor (JEPA) | All fights: humans, AI runs, deaths, take-overs |
| Reward, done, readouts, IDM | All fights |
| Value | All fights (TD learning, Lesson 3) |
| Policy | **Only fights you won** (copying losing play would teach losing) |

The result plays like you, and knows roughly how good each moment is.

### Phase 2: practice in imagination

This is where it starts to beat its teacher:

1. Pick a real moment from the recordings and encode it into `z`.
2. Let the policy act inside the world model for some steps: the predictor imagines what happens.
3. Score the imagined fight with reward and value.
4. Nudge the policy toward actions that led to higher scores.

A **"stay close to the human"** term keeps the policy from drifting into strange play the world model has never seen
and can't predict well. If the policy wanders where the imagination is wrong, it learns from fantasy. The term's strength
is a knob, turned down as the world model earns trust.

**Why imagination?** Terraria runs in real time: one fight is about 2 minutes. Imagination runs thousands of fights in
that time.

### Phase 3: check against reality

The AI plays real fights. Those runs go back into the data, and phases 1 and 2 repeat. Real fights correct the world
model wherever its imagination was wrong. Take-overs (you rescuing it) teach it what to do exactly where it fails.

```
   recordings ──► Phase 1 ──► Phase 2 ──► play real fights ──┐
       ▲                                                     │
       └──────────────── new AI runs + take-overs ◄──────────┘
```

---

## Lesson 6: how it plays

Almost the same as today, 15 times a second:

1. Encode the state's tokens into `z`.
2. The policy suggests a plan for the next 8 steps.
3. Make 128 variations of it.
4. Imagine each one with the predictor, and score it: rewards over 8 steps **plus the value at the end**.
5. Blend the best 16 and repeat a few rounds. Then send the first step only, and plan again next frame.

What's different from today:
- **The score comes from the model,** not a hand-written formula.
- **The value at the end** lets it look past half a second.
- **Heal is an option,** and the planner can weigh it: heal now, or keep dodging? Healing uses Terraria's Quick Heal,
  so the weapon stays selected and nothing needs switching back.
- **Whether planning covers attack and aim** (or stays movement-only) becomes something to test, not a fixed rule.

---

## Common questions

**Are we getting rid of JEPA?**
No. The encoder + predictor, trained to predict the next `z`, is the heart of the design. Phase 2 makes it *more*
important: the policy practices inside it, so the better it predicts, the better the AI gets.

**Is this a known design?**
Yes. It follows TD-MPC2 (Hansen et al.): a world model that predicts summaries (JEPA-style, no reconstruction), with
reward and value heads, planned with sampling from a policy's suggestion. That's what we already have, plus the goal.

**Why not just reinforcement learning, without demos?**
It would start from random button presses. In Terraria, which runs in real time, that would take an impractical number
of fights to learn anything. Demos give a strong start; imagination and real play take it further.

**Does this need lots more data?**
Phase 1 works with what we have. Generality needs variety more than volume: different setups, places and bosses
(see [ROADMAP.md](ROADMAP.md)). Phase 2 multiplies whatever data we have through imagination.

**Will the model get bigger?**
Yes, once several bosses are in the data. Today it's about 227,000 parameters (numbers it learns). A transformer
encoder makes growing it easy: more layers, wider tokens.

---

## Order of work

Each step leaves something working.

| Step | What | Test | Status |
|---|---|---|---|
| 1 | **The mod records the full state** (DATA.md, "Full state"), plus the heal and slot actions. The model still uses the old 59 numbers | Record a few fights, check the columns | **Done** |
| 2 | **Loadouts get healing potions** (9,999 in every loadout), and the AI can press Quick Heal (a 7th action) | Live: it heals when hurt | **Done**, live test pending |
| 3 | **`clean_v2.py` builds tokens,** reward, done and return labels | The arrays look right; rewards line up with hits | **Done** |
| 4 | **Transformer encoder** (`model_v2.py`), same heads as today | Matches or beats today's model on the Eye of Cthulhu | **Done**: held-out move 85%, attack 74%, aim 86% (today's: 85%, 74%, 84%) |
| 5 | **Reward, value and done heads,** used by the planner (`server.py --v2`) | Beats the hand-written scoring in live play | **Built**, live test pending. The reward head can't see hits coming yet (see below) |
| 6 | **Phase 2: imagination training** (`train_v2.py --phase 2`) | Beats the demo-only version | **Built**, live test pending |
| 7 | **Bigger model** | Once several bosses are in the data | |

Step 1 comes first because every fight recorded after it keeps its value through all the later steps.

**What we learned building steps 3–6:**
- **Your own projectiles were missing.** Whether the boss gets hit next step depends on arrows already in the air, and
  the state didn't include them, so the reward head couldn't predict hits (correlation ~0.03). The mod now records
  them (DATA.md, "Your projectiles") and they're a token type. Needs new recordings to take effect.
- **Value learns from the real return-to-go** (recordings hold whole fights, so it's exact), not TD yet. TD comes
  when imagined fights also train the value. Value tracks the real return well (correlation ~0.7).
- **Old recordings** (326 columns) are filled in from their 59 numbers so there's data now. Their stats, buffs, biome
  and projectiles are unknown (0). Drop them once there are enough new recordings.
- **The IDM is dropped** in the new model.

## Words used here

| Word | Meaning |
|---|---|
| `z` | The model's short summary of one moment |
| Encoder | Turns the game state into `z` |
| Predictor | Imagines the next `z` from `z` + an action |
| JEPA | Training a world model by predicting summaries (`z`), not raw data |
| Collapse | The cheat where `z` is the same for everything; VICReg prevents it |
| Head | A small output network that reads `z` for one job |
| Reward | How good one step was |
| Value | Total reward expected from a moment until the fight ends |
| TD learning | Learning value by making each moment's estimate agree with "reward + next moment's value" |
| Token | A small list of numbers describing one thing in the fight |
| Transformer | A network where every token can pay attention to every other |
| Policy | The part that decides what to do |
| Imagination training | Improving the policy on fights the world model imagines |
| Receding horizon | Plan several steps ahead, do only the first, plan again |
