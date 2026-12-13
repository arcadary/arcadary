#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

// A deterministic Mesen stand-in for replay tests. Its picture mixes the frame count with every
// player-one button pressed so far, so a shifted or changed input changes every later picture.
struct system_info {
    const char *name, *version, *extensions;
    bool need_full_path, block_extract;
};
struct game_info { const char *path; const void *data; size_t size; const char *meta; };
struct geometry { unsigned width, height, max_width, max_height; float aspect; };
struct av_info { struct geometry geometry; double fps, sample_rate; };

static bool (*environment)(unsigned, void *);
static void (*video)(const void *, unsigned, unsigned, size_t);
static void (*poll)(void);
static int16_t (*input)(unsigned, unsigned, unsigned, unsigned);
static struct { uint32_t frame, mix; } state;

unsigned retro_api_version(void) { return 1; }
void retro_get_system_info(struct system_info *info)
{
    *info = (struct system_info){"Mesen", "replay stand-in", "nes", false, false};
}
void retro_set_environment(bool (*callback)(unsigned, void *)) { environment = callback; }
void retro_init(void) {}
void retro_deinit(void) {}
void retro_set_video_refresh(void (*callback)(const void *, unsigned, unsigned, size_t)) { video = callback; }
void retro_set_audio_sample(void (*callback)(int16_t, int16_t)) {}
void retro_set_audio_sample_batch(size_t (*callback)(const int16_t *, size_t)) {}
void retro_set_input_poll(void (*callback)(void)) { poll = callback; }
void retro_set_input_state(int16_t (*callback)(unsigned, unsigned, unsigned, unsigned)) { input = callback; }
bool retro_load_game(const struct game_info *game)
{
    unsigned xrgb8888 = 1;
    memset(&state, 0, sizeof state);
    return environment(10, &xrgb8888);
}
void retro_unload_game(void) {}
void retro_get_system_av_info(struct av_info *info)
{
    *info = (struct av_info){{2, 1, 2, 1, 2.0f}, 60.0, 48000.0};
}
void retro_set_controller_port_device(unsigned port, unsigned device) {}
void retro_run(void)
{
    uint32_t buttons = 0;
    poll();
    for (unsigned id = 0; id < 16; id++)
        buttons |= (uint32_t)(input(0, 1, 0, id) & 1) << id;
    state.frame++;
    state.mix = state.mix * 31 + buttons + 1;
    uint32_t picture[2] = {state.frame & 0xffffff, state.mix & 0xffffff};
    video(picture, 2, 1, sizeof picture);
}
void retro_reset(void) {}
void *retro_get_memory_data(unsigned id) { return NULL; }
size_t retro_get_memory_size(unsigned id) { return 0; }
size_t retro_serialize_size(void) { return sizeof state; }
bool retro_serialize(void *data, size_t size)
{
    if (size != sizeof state)
        return false;
    memcpy(data, &state, size);
    return true;
}
bool retro_unserialize(const void *data, size_t size)
{
    if (size != sizeof state)
        return false;
    memcpy(&state, data, size);
    return true;
}
