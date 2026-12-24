// Eater of Worlds fight, Classic difficulty, arena B, early loadout. Written from Terraria's decompiled code
// (tModLoader 2026.10.3.1): Player.HorizontalMovement, JumpMovement, Update_NPCCollision and Hurt, NPC.AI_006_Worms
// for types 13 to 15, and arrow projectiles. worm_sim.py builds it, feeds it and checks it against recordings.
//
// Order of one tick, as in the game: player, then segments in id order, then arrows.
// The planner runs LANES versions of the fight side by side, so the fight itself is written for LANES at once.
#include <math.h>
#include <stdint.h>
#include <string.h>

#define SEGS 72
#define LANES 8
#define ARROWS 8
#define SIZE 38            // segment hitbox, and the distance between segments
#define PW 20              // player hitbox
#define PH 42
enum { HEAD = 13, BODY = 14, TAIL = 15 };
enum { SOLID = 1, PLATFORM = 3 };

typedef struct {
    int32_t x0, y0, w, h;
    const uint8_t *code;     // [h][w] tile classes as in the recordings
    const int32_t *blocks;   // [h + 1][w + 1] how many solid or platform tiles lie above and left of each corner
} Arena;

typedef struct {
    float x, y, vx, vy;                     // top left corner, pixels and pixels per tick
    int32_t jump, released, cloud, immune;  // rise ticks left, Jump was up, double jump unused, immunity ticks left
    int32_t flight;                         // rocketTime is full: no vertical speed before gravity (a recorded field)
} Player;

typedef struct {
    Player p;
    int32_t hp, potion, regen_time, regen_count;            // potion: ticks until the next one
    int32_t n;                                               // segments, in id order
    float x[SEGS], y[SEGS], vx[SEGS], vy[SEGS];              // top left corners
    int32_t type[SEGS], lead[SEGS], follow[SEGS];            // type 0 = dead; lead, follow = index or -1
    int32_t life[SEGS], fire[SEGS], dig[SEGS], id[SEGS];
    float ax[ARROWS], ay[ARROWS], avx[ARROWS], avy[ARROWS];
    int32_t age[ARROWS], cooldown, target;                   // age -1 = no arrow; target = segment index or -1
    int32_t tick, hits, damage, regen;                       // regen: health per second x 2
    int32_t state[SEGS], since[SEGS];                        // its head digs (1) or not (0), and the ticks since that changed
    uint64_t rng;
} World;

static inline int tile(const Arena *a, int x, int y) {
    x -= a->x0; y -= a->y0;
    return x < 0 || y < 0 || x >= a->w || y >= a->h ? SOLID : a->code[y * a->w + x];
}
static inline int to_tile(float pixels) { return (int)floorf(pixels / 16.f); }

static uint32_t roll(World *w, uint32_t sides) {             // xorshift
    w->rng ^= w->rng << 13; w->rng ^= w->rng >> 7; w->rng ^= w->rng << 17;
    return (uint32_t)((w->rng >> 32) % sides);
}

// ---- Player --------------------------------------------------------------------------------------------------

static int row_has(const Arena *a, float left, int row, int kind) {
    for (int x = to_tile(left); x <= to_tile(left + PW - 0.001f); x++)
        if (tile(a, x, row) == kind) return 1;
    return 0;
}

// Keys, running, jumping and gravity: everything before the hit check.
static inline void player_speed(Player *p, int action) {
    int jump_key = action >= 3 && action <= 5, side = action % 3 == 1 ? -1 : action % 3 == 2 ? 1 : 0;
    int grounded = p->vy == 0.f;
    float along = p->vx * side, slow = grounded ? 0.2f : 0.1f;
    if (side && along < 3.3f) p->vx = (along + (along < -0.2f ? 0.2f : 0.f) + 0.088f) * side;
    else if (side && along < 6.f) { if (grounded) p->vx = (along + 0.0176f) * side; }
    else p->vx = p->vx > slow ? p->vx - slow : p->vx < -slow ? p->vx + slow : 0.f;

    if (grounded) p->cloud = 1;
    if (jump_key) {
        if (p->jump > 0) {
            if (grounded) p->jump = 0; else { p->vy = -5.01f; p->jump--; }
        } else if (p->released && (grounded || p->cloud)) {
            p->vy = -5.01f;
            p->jump = grounded ? 15 : 11;
            if (!grounded) p->cloud = 0;
        }
    } else p->jump = 0;
    p->released = !jump_key;
    p->flight = p->vy == 0.f;
    p->vy = fminf(p->vy + 0.4f, 10.f);
}

// Walls, floors, platforms and ceilings.
static inline void player_move(Player *p, int action, const Arena *a) {
    float feet = p->y + PH;
    if (p->vx != 0.f) {
        int column = to_tile(p->x + p->vx + (p->vx > 0 ? PW - 0.001f : 0.f)), blocked = 0;
        for (int y = to_tile(p->y + 1); y <= to_tile(feet - 1); y++) blocked |= tile(a, column, y) == SOLID;
        if (blocked) p->vx = 0.f; else p->x += p->vx;
    }
    if (p->vy > 0) {
        int row = to_tile(feet + p->vy - 0.001f), through = action >= 6 && p->vy <= 1.f;
        if (row * 16 >= feet - 0.001f && (row_has(a, p->x, row, SOLID) || (!through && row_has(a, p->x, row, PLATFORM))))
            p->vy = row * 16 - feet;  // the landing tick keeps the distance fallen as the speed
        p->y += p->vy;
    } else {
        p->y += p->vy;
        int row = to_tile(p->y);
        if (row_has(a, p->x, row, SOLID)) { p->y = (row + 1) * 16; p->vy = 0.01f; }
    }
}

static inline void knock_back(Player *p, float segment_x) {
    p->vx = segment_x + SIZE / 2 < p->x + PW / 2 ? 4.5f : -4.5f;
    p->vy = -3.5f;
    p->immune = 40;
}

// ---- Worm ----------------------------------------------------------------------------------------------------

// Whether a segment overlaps a block or platform. x, y: its top left corner.
static inline int touches_tiles(const Arena *a, float x, float y) {
    int x1 = to_tile(x) - a->x0, y1 = to_tile(y) - a->y0, stride = a->w + 1;
    int x2 = (int)ceilf((x + SIZE) / 16.f) - a->x0, y2 = (int)ceilf((y + SIZE) / 16.f) - a->y0;
    if (x1 < 0 || y1 < 0 || x2 > a->w || y2 > a->h) return 1;  // rock
    const int32_t *top = a->blocks + y1 * stride, *bottom = a->blocks + y2 * stride;
    return bottom[x2] - bottom[x1] - top[x2] + top[x1] > 0;
}

static inline float toward(float speed, float wanted, float by) {
    return speed < wanted ? speed + by : speed > wanted ? speed - by : speed;
}

// AI_006_Worms, the head's branch. Returns whether it is digging (it can only steer then).
static int move_head(float *x, float *y, float *vx, float *vy, const Player *p, const Arena *a) {
    const float top = 10.f, turn = 0.07f;
    float px = p->x + PW * 0.5f, py = p->y + PH * 0.5f;
    float dx = (int)(px / 16) * 16 - (int)((*x + SIZE * 0.5f) / 16) * 16;
    float dy = (int)(py / 16) * 16 - (int)((*y + SIZE * 0.5f) / 16) * 16;
    int digging = touches_tiles(a, *x, *y);
    if (!digging) {  // also "digs" when the player is over 1,000 pixels away
        int bx = (int)p->x - 1000, by = (int)p->y - 1000;
        digging = !((int)*x < bx + 2000 && bx < (int)*x + SIZE && (int)*y < by + 2000 && by < (int)*y + SIZE);
    }
    if (!digging) {
        *vy = fminf(*vy + 0.11f, top);
        if (fabsf(*vx) + fabsf(*vy) < top * 0.4f) *vx += *vx < 0 ? -turn * 1.1f : turn * 1.1f;
        else if (*vy == top) *vx = toward(*vx, dx, turn);
        else if (*vy > 4.f) *vx += *vx < 0 ? turn * 0.9f : -turn * 0.9f;
    } else {
        float distance = sqrtf(dx * dx + dy * dy), wide = fabsf(dx), tall = fabsf(dy);
        float scale = distance > 0 ? top / distance : 0.f;
        dx *= scale; dy *= scale;
        if ((*vx > 0 && dx > 0) || (*vx < 0 && dx < 0) || (*vy > 0 && dy > 0) || (*vy < 0 && dy < 0)) {
            *vx = toward(*vx, dx, turn);
            *vy = toward(*vy, dy, turn);
            if (fabsf(dy) < top * 0.2f && ((*vx > 0 && dx < 0) || (*vx < 0 && dx > 0))) *vy += *vy > 0 ? turn * 2 : -turn * 2;
            if (fabsf(dx) < top * 0.2f && ((*vy > 0 && dy < 0) || (*vy < 0 && dy > 0))) *vx += *vx > 0 ? turn * 2 : -turn * 2;
        } else if (wide > tall) {
            *vx = toward(*vx, dx, turn * 1.1f);
            if (fabsf(*vx) + fabsf(*vy) < top * 0.5f) *vy += *vy > 0 ? turn : -turn;
        } else {
            *vy = toward(*vy, dy, turn * 1.1f);
            if (fabsf(*vx) + fabsf(*vy) < top * 0.5f) *vx += *vx > 0 ? turn : -turn;
        }
    }
    *x += *vx;
    *y += *vy;
    return digging;
}

static inline void follow_leader(float *x, float *y, float lead_x, float lead_y) {
    float dx = lead_x - *x, dy = lead_y - *y, distance = sqrtf(dx * dx + dy * dy);
    float part = distance > 0 ? (distance - SIZE) / distance : 0.f;
    *x += dx * part;
    *y += dy * part;
}

static void follow_leaders(float *restrict x, float *restrict y, const float *restrict lead_x, const float *restrict lead_y) {
    for (int l = 0; l < LANES; l++) follow_leader(&x[l], &y[l], lead_x[l], lead_y[l]);
}

static const int CONTACT_DAMAGE[3] = {22, 13, 11};           // head, body, tail
static const int DEFENSE[3] = {2, 4, 8};

// Deaths and splits, checked by each segment in turn. A cut body becomes a head or a tail.
static void split(World *w, int k) {
    #define GONE(j) ((j) < 0 || !w->type[j])
    if ((w->type[k] != TAIL && GONE(w->follow[k]) && (w->type[k] == HEAD || GONE(w->lead[k])))
        || (w->type[k] == TAIL && GONE(w->lead[k]))) { w->type[k] = 0; return; }
    if (w->type[k] == BODY && GONE(w->lead[k])) { w->type[k] = HEAD; w->lead[k] = -1; w->vx[k] = w->vy[k] = 0; }
    if (w->type[k] == BODY && GONE(w->follow[k])) { w->type[k] = TAIL; w->follow[k] = -1; }
}

// ---- Auto-combat ---------------------------------------------------------------------------------------------

static void pick_target(World *w, const Arena *a) {          // TargetPicker.Pick: the nearest in the view box and in sight
    float cx = w->p.x + PW / 2, cy = w->p.y + PH / 2, best = 1e18f;
    w->target = -1;
    for (int k = 0; k < w->n; k++) {
        if (!w->type[k]) continue;
        float x = w->x[k] + SIZE / 2, y = w->y[k] + SIZE / 2, dx = x - cx, dy = y - cy, d = dx * dx + dy * dy;
        if (d < best && fabsf(dx) <= 960 && fabsf(dy) <= 540 && tile(a, to_tile(x), to_tile(y)) != SOLID) { best = d; w->target = k; }
    }
}

static void shoot(World *w) {                                // Tendon Bow with Flaming Arrows, one shot every 30 ticks
    if (w->cooldown > 0) { w->cooldown--; return; }
    if (w->target < 0 || !w->type[w->target]) return;
    float cx = w->p.x + PW / 2, cy = w->p.y + PH / 2, speed = 10.2f;
    float dx = w->x[w->target] + SIZE / 2 - cx, dy = w->y[w->target] + SIZE / 2 - cy, flight = sqrtf(dx * dx + dy * dy) / speed;
    dy -= fminf(48.f, 0.015f * flight * (flight + 1));       // TargetPicker.AimPoint
    float d = sqrtf(dx * dx + dy * dy);
    for (int i = 0; i < ARROWS && d > 0; i++)
        if (w->age[i] < 0) {
            w->ax[i] = cx; w->ay[i] = cy; w->avx[i] = dx / d * speed; w->avy[i] = dy / d * speed; w->age[i] = 0;
            break;
        }
    w->cooldown = 29;
}

static void move_arrows(World *w, const Arena *a) {
    for (int i = 0; i < ARROWS; i++) {
        if (w->age[i] < 0) continue;
        if (++w->age[i] > 15) w->avy[i] += 0.1f;
        w->ax[i] += w->avx[i]; w->ay[i] += w->avy[i];
        if (tile(a, to_tile(w->ax[i]), to_tile(w->ay[i])) == SOLID) { w->age[i] = -1; continue; }
        for (int k = 0; k < w->n; k++)
            if (w->type[k] && fabsf(w->x[k] + SIZE / 2 - w->ax[i]) < SIZE / 2 + 5 && fabsf(w->y[k] + SIZE / 2 - w->ay[i]) < SIZE / 2 + 5) {
                int damage = (int)roundf(26 * (0.85f + roll(w, 31) / 100.f) - DEFENSE[w->type[k] - HEAD] / 2.f);
                w->life[k] -= roll(w, 100) < 8 ? damage * 2 : damage;
                if (roll(w, 3) == 0) w->fire[k] = 180;
                if (w->life[k] <= 0) w->type[k] = 0;
                w->age[i] = -1;
                break;
            }
    }
}

static void heal(World *w) {                                 // Player.UpdateLifeRegen and AutoCombat.TryHeal
    static const int STAGES[9] = {300, 600, 900, 1200, 1500, 1800, 2400, 3000, 3600};
    if (w->potion > 0) w->potion--;
    if (w->hp <= 50 && w->potion == 0) { w->hp += 50; w->potion = 3600; }
    if (w->regen_time < 3600) w->regen_time++;
    float natural = 0;
    for (int i = 0; i < 9; i++) natural += w->regen_time >= STAGES[i];
    natural *= (w->p.vx != 0 ? 0.5f : 1.25f) * 1.1f * 0.3625f;
    w->regen = 5 + (int)rintf(natural);
    w->regen_count += w->regen;                              // band, campfire and lantern give 5 (2.5 HP per second)
    while (w->regen_count >= 120) { w->regen_count -= 120; if (w->hp < 100) w->hp++; }
}

// ---- The fight -----------------------------------------------------------------------------------------------

void world_tick(World *w, const Arena *a, int action, int shooting) {
    Player *p = &w->p;
    if (p->immune > 0) p->immune--;
    heal(w);
    if (shooting) {
        if (w->tick % 3 == 0) pick_target(w, a);
        shoot(w);
    }
    player_speed(p, action);
    for (int k = 0; k < w->n && p->immune == 0; k++)
        if (w->type[k] && (int)p->x < (int)w->x[k] + SIZE && (int)w->x[k] < (int)p->x + PW
            && (int)p->y < (int)w->y[k] + SIZE && (int)w->y[k] < (int)p->y + PH) {
            int damage = (int)roundf(CONTACT_DAMAGE[w->type[k] - HEAD] * (0.85f + roll(w, 31) / 100.f)) - 7;
            if (damage < 1) damage = 1;
            w->hp -= damage; w->damage += damage; w->hits++; w->regen_time = 0;
            knock_back(p, w->x[k]);
        }
    player_move(p, action, a);
    for (int k = 0; k < w->n; k++) {
        if (!w->type[k]) continue;
        if (w->fire[k] > 0 && w->fire[k]-- % 15 == 0 && --w->life[k] <= 0) { w->type[k] = 0; continue; }
        split(w, k);
        if (w->type[k] == HEAD) w->dig[k] = move_head(&w->x[k], &w->y[k], &w->vx[k], &w->vy[k], p, a);
        else if (w->type[k]) follow_leader(&w->x[k], &w->y[k], w->x[w->lead[k]], w->y[w->lead[k]]);
    }
    if (shooting) move_arrows(w, a);
    for (int k = 0; k < w->n; k++) {                         // BossStateTracker
        int head = k;
        while (w->type[k] && w->type[head] != HEAD && w->lead[head] >= 0 && w->type[w->lead[head]]) head = w->lead[head];
        int state = w->type[head] == HEAD ? w->dig[head] : -1;
        w->since[k] = state == w->state[k] ? w->since[k] + 1 : 0;
        w->state[k] = state;
    }
    w->tick++;
}

// Play `plans` [count][steps] from w without shooting, and grade each one:
//   out[i][0]  damage taken, each hit counting less the later it comes (halves every `half_life` ticks)
//   out[i][1]  closeness: average over the ticks of (1 - gap / wanted)^2 for gaps to the worm below `wanted` tiles
//   out[i][2]  tick of the first hit, or steps * 3
void grade_plans(const World *now, const Arena *a, const uint8_t *plans, int count, int steps, float wanted, float half_life,
                 float *out) {
    World copy = *now, *w = &copy;
    for (int pass = 0; pass < 2; pass++)     // an arrow may just have killed a segment: split the worm first, so that
        for (int k = 0; k < w->n; k++)       // every body and tail has a living leader
            if (w->type[k]) split(w, k);
    int alive[SEGS], n = 0, slot[SEGS];
    for (int k = 0; k < w->n; k++) if (w->type[k]) { slot[k] = n; alive[n++] = k; }
    int type[SEGS], lead[SEGS];
    for (int s = 0; s < n; s++) { type[s] = w->type[alive[s]]; lead[s] = type[s] == HEAD || !w->type[w->lead[alive[s]]] ? -1 : slot[w->lead[alive[s]]]; }

    for (int first = 0; first < count; first += LANES) {
        int lanes = count - first < LANES ? count - first : LANES;
        float x[SEGS][LANES], y[SEGS][LANES], vx[SEGS][LANES], vy[SEGS][LANES];
        float cost[LANES] = {0}, close[LANES] = {0}, first_hit[LANES];
        Player p[LANES];
        for (int l = 0; l < LANES; l++) { p[l] = w->p; first_hit[l] = steps * 3; }
        for (int s = 0; s < n; s++) for (int l = 0; l < LANES; l++) {
            x[s][l] = w->x[alive[s]]; y[s][l] = w->y[alive[s]]; vx[s][l] = w->vx[alive[s]]; vy[s][l] = w->vy[alive[s]];
        }
        for (int t = 0; t < steps * 3; t++) {
            float left[LANES], top[LANES], gap[LANES]; int touched[LANES];
            for (int l = 0; l < LANES; l++) {
                if (p[l].immune > 0) p[l].immune--;
                player_speed(&p[l], plans[(first + l < count ? first + l : first) * steps + t / 3]);
                left[l] = p[l].x; top[l] = p[l].y; gap[l] = 1e9f; touched[l] = -1;
            }
            // The gap between hitboxes. Negative: they overlap.
            for (int s = 0; s < n; s++) for (int l = 0; l < LANES; l++) {
                float gx = fabsf(x[s][l] + SIZE / 2 - left[l] - PW / 2) - (SIZE + PW) / 2;
                float gy = fabsf(y[s][l] + SIZE / 2 - top[l] - PH / 2) - (SIZE + PH) / 2;
                float g = gx > gy ? gx : gy;
                touched[l] = g < 0 && touched[l] < 0 ? s : touched[l];
                gap[l] = g < gap[l] ? g : gap[l];
            }
            for (int l = 0; l < lanes; l++) {
                if (p[l].immune == 0) {
                    float near = 1 - fmaxf(gap[l], 0) / 16 / wanted;
                    if (near > 0) close[l] += near * near;
                    if (touched[l] >= 0) {
                        cost[l] += (CONTACT_DAMAGE[type[touched[l]] - HEAD] - 7) * exp2f(-t / half_life);
                        if (first_hit[l] == steps * 3) first_hit[l] = t;
                        knock_back(&p[l], x[touched[l]][l]);
                    }
                }
                player_move(&p[l], plans[(first + l) * steps + t / 3], a);
            }
            for (int s = 0; s < n; s++) {
                if (type[s] == HEAD) for (int l = 0; l < lanes; l++) move_head(&x[s][l], &y[s][l], &vx[s][l], &vy[s][l], &p[l], a);
                else if (lead[s] >= 0) follow_leaders(x[s], y[s], x[lead[s]], y[lead[s]]);
            }
        }
        for (int l = 0; l < lanes; l++) {
            out[(first + l) * 3] = cost[l]; out[(first + l) * 3 + 1] = close[l] / (steps * 3); out[(first + l) * 3 + 2] = first_hit[l];
        }
    }
}
