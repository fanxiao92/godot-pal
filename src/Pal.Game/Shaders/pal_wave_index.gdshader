// Route C background wave shader: exact PAL_ApplyWave (scene.c:404-417) horizontal cyclic
// parabola displacement on the 320x200 BgIndexViewport. Sprites, foreground Cover, and UI
// are composited after this pass and experience zero wave displacement.
shader_type canvas_item;
render_mode blend_disabled;

uniform int wave_level = 0;
uniform int wave_phase = 0;

void fragment() {
	ivec2 tex_size = textureSize(TEXTURE, 0);
	int x = clamp(int(floor(UV.x * float(tex_size.x))), 0, tex_size.x - 1);
	int y = clamp(int(floor(UV.y * float(tex_size.y))), 0, tex_size.y - 1);

	int src_x = x;
	if (wave_level > 0 && wave_level < 256) {
		int a = (wave_phase + y) & 31;
		int half_i = a & 15;
		// Exact SDLPAL parabola: sum_{k=0..i} (60 - 8k) = (i + 1) * (60 - 4 * i)
		int a_val = (half_i + 1) * (60 - 4 * half_i);
		int shift = (a_val * wave_level) / 256;
		if (a >= 16) {
			shift = 320 - shift;
		}
		src_x = (x + shift) % 320;
	}

	vec4 raw = texelFetch(TEXTURE, ivec2(src_x, y), 0);
	COLOR = vec4(raw.r, 0.0, 0.0, 1.0);
}
