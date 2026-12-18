// Route C final 320x200 display shader:
// - 256x1 RGBA8 LUT nearest lookup (zero interpolation bleed, zero sRGB drift)
// - 0x00A6 / 0x008E pure-GPU screen backup/restore (fade_step == -2)
// - 0x0073 / 0x009B exact VIDEO_FadeScreen 16-level 6-phase interlaced nibble blend (fade_step 0..71)
// - 0x0035 vertical screen shake with black letterbox fill (shake_offset_y)
shader_type canvas_item;

uniform sampler2D palette_lut : filter_nearest, repeat_disable;
uniform sampler2D backup_tex : filter_nearest, repeat_disable;
// fade_step: -1 = normal current scene; -2 = pure backup_tex (0x008E restore);
// 0..71 = VIDEO_FadeScreen substep (pass * 6 + phase, pass in 0..11, phase in 0..5)
uniform int fade_step = -1;
uniform int shake_offset_y = 0;
uniform bool remap_old_white = false;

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
				int steps = (fade_step - phase_j) / 6;
				int target_lo = cur_idx & 0x0F;
				int bak_lo = bak_idx & 0x0F;
				int diff = target_lo - bak_lo;
				int stepped_lo = bak_lo + clamp(diff, -steps, steps);
				final_idx = (cur_idx & 0xF0) | (stepped_lo & 0x0F);
			}
		}

		// This pass sees only the composed scene. New text samples the unmodified UI LUT.
		if (remap_old_white && final_idx == 0x4F) { final_idx = 0x4E; }
		vec3 rgb = texelFetch(palette_lut, ivec2(final_idx, 0), 0).rgb;
		COLOR = vec4(rgb, 1.0);
	}
}
