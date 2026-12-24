// What every simulated fight shares: the arena's tiles, and the player with the "early" accessories (Hermes Boots,
// Anklet of the Wind, Cloud in a Bottle). Written from Terraria's decompiled code (tModLoader 2026.10.3.1):
// Player.HorizontalMovement, JumpMovement, DryCollision, UpdateLifeRegen, Hurt.
//
// Order inside the player's tick, as in the game: immunity and healing, player_speed, contact with enemies (hurt),
// player_move. Another loadout has other speeds, jumps, health and potions: check.py shows when these don't fit.
#include <math.h>
#include <stdint.h>
#include <string.h>

#define PW 20              // player hitbox
#define PH 42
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
    int32_t hp, potion;                     // potion: ticks until the next one
    int32_t regen_time, regen_count, regen; // regen: health per second x 2
    int32_t cooldown;                       // ticks until the next shot
    int32_t hits, damage;                   // taken so far
} Player;

static inline int tile(const Arena *a, int x, int y) {
    x -= a->x0; y -= a->y0;
    return x < 0 || y < 0 || x >= a->w || y >= a->h ? SOLID : a->code[y * a->w + x];
}
static inline int to_tile(float pixels) { return (int)floorf(pixels / 16.f); }


// Whether a square hitbox overlaps a block or platform. x, y: its top left corner.
static inline int touches_tiles(const Arena *a, float x, float y, float size) {
    int x1 = to_tile(x) - a->x0, y1 = to_tile(y) - a->y0, stride = a->w + 1;
    int x2 = (int)ceilf((x + size) / 16.f) - a->x0, y2 = (int)ceilf((y + size) / 16.f) - a->y0;
    if (x1 < 0 || y1 < 0 || x2 > a->w || y2 > a->h) return 1;  // rock
    const int32_t *top = a->blocks + y1 * stride, *bottom = a->blocks + y2 * stride;
    return bottom[x2] - bottom[x1] - top[x2] + top[x1] > 0;
}

static uint32_t roll(uint64_t *rng, uint32_t sides) {        // xorshift
    *rng ^= *rng << 13; *rng ^= *rng >> 7; *rng ^= *rng << 17;
    return (uint32_t)((*rng >> 32) % sides);
}

static inline float toward(float speed, float wanted, float by) {
    return speed < wanted ? speed + by : speed > wanted ? speed - by : speed;
}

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

// enemy_x: the center of what hit the player.
static inline void knock_back(Player *p, float enemy_x) {
    p->vx = enemy_x < p->x + PW / 2 ? 4.5f : -4.5f;
    p->vy = -3.5f;
    p->immune = 40;
}

// A hit in Classic difficulty: 85% to 115% of the enemy's damage, minus half the player's defense.
static inline void hurt(Player *p, int enemy_damage, int defense, float enemy_x, uint64_t *rng) {
    int damage = (int)roundf(enemy_damage * (0.85f + roll(rng, 31) / 100.f)) - defense / 2;
    if (damage < 1) damage = 1;
    p->hp -= damage; p->damage += damage; p->hits++; p->regen_time = 0;
    knock_back(p, enemy_x);
}

// Player.UpdateLifeRegen and AutoCombat.TryHeal. base: half health points per second from items and furniture.
static inline void heal(Player *p, int max_hp, int potion_heals, int base) {
    static const int STAGES[9] = {300, 600, 900, 1200, 1500, 1800, 2400, 3000, 3600};
    if (p->potion > 0) p->potion--;
    if (p->hp <= max_hp - potion_heals && p->potion == 0) { p->hp += potion_heals; p->potion = 3600; }
    if (p->regen_time < 3600) p->regen_time++;
    float natural = 0;
    for (int i = 0; i < 9; i++) natural += p->regen_time >= STAGES[i];
    natural *= (p->vx != 0 ? 0.5f : 1.25f) * 1.1f * (max_hp / 400.f * 0.85f + 0.15f);  // 1.1: a campfire is near
    p->regen = base + (int)rintf(natural);
    p->regen_count += p->regen;
    while (p->regen_count >= 120) { p->regen_count -= 120; if (p->hp < max_hp) p->hp++; }
}
