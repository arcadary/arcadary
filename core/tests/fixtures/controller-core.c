#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

struct system_info {
    const char *name, *version, *extensions;
    bool need_full_path, block_extract;
};
struct game_info { const char *path; const uint8_t *data; size_t size; const char *meta; };
struct geometry { unsigned width, height, max_width, max_height; float aspect; };
struct av_info { struct geometry geometry; double fps, sample_rate; };
struct controller_description { const char *description; unsigned id; };
struct controller_info { const struct controller_description *types; unsigned count; };

static const struct controller_description pad[] = {{"Auto", 1}};
static const struct controller_description second_pad[] = {{"Auto", 1}, {"Zapper", 262}};
static const struct controller_description expansion[] = {{"Auto", 1}, {"Ascii Turbo File", 256}};
static const struct controller_description named_expansion[] = {{"None", 42}, {"Expansion Port", 1}};
static const struct controller_info pinned_ports[] = {
    {pad, 1}, {second_pad, 2}, {pad, 1}, {expansion, 2}, {NULL, 0}
};
static const struct controller_info named_ports[] = {
    {pad, 1}, {second_pad, 2}, {named_expansion, 2}, {NULL, 0}
};

static bool (*environment)(unsigned, void *);
static void (*video)(const void *, unsigned, unsigned, size_t);
static bool loaded, named;
static short (*input)(unsigned, unsigned, unsigned, unsigned);
#ifdef TEST_VICE
static void (*set_led)(int, int);
#endif
static unsigned calls;
static uint32_t setup_pixel;
static uint8_t battery;

unsigned retro_api_version(void) { return 1; }
void retro_get_system_info(struct system_info *info)
{
#ifdef TEST_MAME
    *info = (struct system_info){"MAME", "stand-in", "zip", true, true};
#elif defined(TEST_N64)
    *info = (struct system_info){"Mupen64Plus-Next", "stand-in", "z64", false, false};
#elif defined(TEST_VICE)
    *info = (struct system_info){"VICE x64sc", "stand-in", "t64", false, false};
#elif defined(TEST_SNES)
    *info = (struct system_info){"bsnes", "stand-in", "sfc", false, false};
#else
    *info = (struct system_info){"Mesen", "stand-in", "nes", false, false};
#endif
}
void retro_set_environment(bool (*callback)(unsigned, void *))
{
    environment = callback;
#ifdef TEST_VICE
    environment(46 | 0x10000, &set_led);
#endif
    environment(35, (void *)pinned_ports);
}
void retro_init(void) {}
void retro_deinit(void) {}
void retro_set_video_refresh(void (*callback)(const void *, unsigned, unsigned, size_t)) { video = callback; }
void retro_set_audio_sample(void (*callback)(short, short)) {}
void retro_set_audio_sample_batch(size_t (*callback)(const short *, size_t)) {}
void retro_set_input_poll(void (*callback)(void)) {}
void retro_set_input_state(short (*callback)(unsigned, unsigned, unsigned, unsigned)) { input = callback; }
bool retro_load_game(const struct game_info *game)
{
    unsigned xrgb8888 = 1;
    loaded = environment(10, &xrgb8888);
    named = game->data && game->data[12] != 0;
    if (named)
        environment(35, (void *)named_ports);
    battery = calls = setup_pixel = 0;
#if !defined(TEST_MAME) && !defined(TEST_N64) && !defined(TEST_VICE) && !defined(TEST_SNES)
    // Report the sprite option in bit 1 of blue. Flag unexpected values or raw catalog options.
    struct { const char *key, *value; } option = {"mesen_nospritelimit", NULL};
    if (environment(15, &option))
        setup_pixel |= option.value && strcmp(option.value, "enabled") == 0 ? 2 : 128;
    option.key = "mesen_palette";
    if (environment(15, &option))
        setup_pixel |= 128;
#endif
    return loaded;
}
void retro_unload_game(void) { loaded = false; }
void retro_get_system_av_info(struct av_info *info)
{
    *info = (struct av_info){{1, 1, 1, 1, 1.0f}, 60.0, 48000.0};
}

void retro_set_controller_port_device(unsigned port, unsigned device)
{
    // Encode the ordered startup calls in RGB so the test observes the configuration at the first frame.
    if (loaded && calls == 0 && port == 0 && device == 1)
        setup_pixel |= 0x010000;
    else if (loaded && calls == 1 && port == 1 && device == 1)
        setup_pixel |= 0x000100;
    else if (loaded && calls == 1 && port == 1 && device == 262)
        setup_pixel |= 0x000200;
    else if (loaded && calls == 2 && port == (named ? 2 : 3) && device == (named ? 42 : 0))
        setup_pixel |= 0x000001;
    else
        setup_pixel |= 0x800000;
    ++calls;
}
#ifdef TEST_VICE
static uint32_t steady;
int resources_set_int(const char *name, int value)
{
    steady += value == 0 && strstr(name, "WobbleAmplitude") != NULL;
    return 0;
}
void lib_rand_seed(uint64_t seed) {}
#endif
void retro_run(void)
{
#ifdef TEST_VICE
    // Light the power lamp on every frame and the drive lamp on the second.
    set_led(0, 1);
    set_led(1, battery == 1);
    // Report how many tape and drive wobble settings the launcher turned off.
    setup_pixel = steady;
#endif
#ifdef TEST_N64
    struct { const char *key, *value; } option = {"mupen64plus-astick-sensitivity", NULL};
    setup_pixel = environment(15, &option) && option.value ? (uint32_t)atoi(option.value) : 0;
#endif
#ifdef TEST_SNES
    // Report bsnes's power-on memory option: 1 for None, 2 for anything else or nothing.
    struct { const char *key, *value; } entropy = {"bsnes_entropy", NULL};
    setup_pixel = environment(15, &entropy) && entropy.value && strcmp(entropy.value, "None") == 0 ? 1 : 2;
#endif
#ifdef TEST_MAME
    // Each port reports the high bytes of steering, brake and accelerator in RGB.
    uint32_t players[2];
    for (unsigned p = 0; p < 2; ++p)
        players[p] = ((uint32_t)(uint8_t)(input(p, 5, 0, 0) >> 8) << 16)
                   | (input(p, 5, 2, 12) & 0xff00) | (input(p, 5, 2, 13) >> 8);
    video(players, 2, 1, sizeof players);
    return;
#endif
    ++battery;
    video(&setup_pixel, 1, 1, sizeof(setup_pixel));
}
void retro_reset(void) {}
void *retro_get_memory_data(unsigned id) { return id == 0 ? &battery : NULL; }
size_t retro_get_memory_size(unsigned id) { return id == 0 ? sizeof(battery) : 0; }
size_t retro_serialize_size(void) { return sizeof(setup_pixel); }
bool retro_serialize(void *data, size_t size)
{
    if (size != sizeof(setup_pixel))
        return false;
    memcpy(data, &setup_pixel, size);
    return true;
}
bool retro_unserialize(const void *data, size_t size)
{
    return size == sizeof(setup_pixel) && memcmp(data, &setup_pixel, size) == 0;
}
