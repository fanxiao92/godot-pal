// PROTOTYPE (Issue #304) — Throwaway shader verifying 256x1 RGBA8 LUT, 0x00A6/0x008E backup/restore,
// exact VIDEO_FadeScreen 6-phase interlaced nibble blend, and 0x0035 vertical shake.
shader_type canvas_item;

uniform sampler2D palette_lut : filter_nearest, repeat_disable;
uniform sampler2D backup_tex : filter_nearest, repeat_disable;
// fade_step: -1 = normal current scene; -2 = pure backup_tex (0x008E restore);
// 0..71 = VIDEO_FadeScreen step (i*6 + j, i in 0..11, j in 0..5)
uniform int fade_step = -1;
uniform int shake_offset_y = 0;

void fragment() {
	ivec2 tex_size = textureSize(TEXTURE, 0);
	int x = clamp(int(floor(UV.x * float(tex_size.x))), 0, tex_size.x - 1);
	int y = clamp(int(floor(UV.y * float(tex_size.y))), 0, tex_size.y - 1);
	int src_y = y - shake_offset_y;

	if (src_y < 0 || src_y >= tex_size.y) {
		COLOR = vec4(0.0, 0.0, 0.0, 1.0);
	} else {
		int cur_idx = int(round(texelFetch(TEXTURE, ivec2(x, src_y), 0).r * 255.0));
		int final_idx = cur_idx;

		if (fade_step == -2) {
			final_idx = int(round(texelFetch(backup_tex, ivec2(x, src_y), 0).r * 255.0));
		} else if (fade_step >= 0) {
			int bak_idx = int(round(texelFetch(backup_tex, ivec2(x, src_y), 0).r * 255.0));
			int k = src_y * 320 + x;
			int rem = k % 6;
			// Exact SDLPAL video.c:1152 rgIndex[6] = {0, 3, 1, 5, 2, 4}
			// Inverse map: rem -> j phase order
			int phase_j = 0;
			if (rem == 0) { phase_j = 0; }
			else if (rem == 3) { phase_j = 1; }
			else if (rem == 1) { phase_j = 2; }
			else if (rem == 5) { phase_j = 3; }
			else if (rem == 2) { phase_j = 4; }
			else { phase_j = 5; }

			if (fade_step < phase_j) {
				final_idx = bak_idx;
			} else {
				// Number of iterations with i > 0 that have touched this pixel
				int steps = (fade_step - phase_j) / 6;
				int target_lo = cur_idx & 0x0F;
				int bak_lo = bak_idx & 0x0F;
				int diff = target_lo - bak_lo;
				int stepped_lo = bak_lo + clamp(diff, -steps, steps);
				final_idx = (cur_idx & 0xF0) | (stepped_lo & 0x0F);
			}
		}

		vec3 rgb = texelFetch(palette_lut, ivec2(final_idx, 0), 0).rgb;
		COLOR = vec4(rgb, 1.0);
	}
}
