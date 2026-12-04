// Route C layered hybrid UI LUT shader (#415 / M14-4):
// - Samples RG8 indexed UI slices or batched indexed text buffers (R = 8-bit palette index, G = alpha)
// - Looks up the shared 256x1 RGBA8 palette_lut without mutating palette slots or passing through BackupIndexViewport
// - Supports battle/UI low-nibble color_shift, PAL_RLEBlitMonoColor mono_color_index tinting,
//   sentinel 0xF9 -> 0xF9 + selected_blink_slot (0..5) dynamic 6-color selected blink,
//   and 6px box shadow silhouette pass (shadow_only).
shader_type canvas_item;

uniform sampler2D palette_lut : filter_nearest, repeat_disable;
uniform int color_shift = 0;
uniform int mono_color_index = -1;
uniform int selected_blink_slot = -1;
uniform bool shadow_only = false;
uniform float shadow_alpha = 0.5;

void fragment() {
	vec4 raw = texture(TEXTURE, UV);
	if (raw.g < 0.5) {
		discard;
	}

	if (shadow_only) {
		COLOR = vec4(0.0, 0.0, 0.0, shadow_alpha);
	} else {
		int idx = int(round(raw.r * 255.0));
		int final_idx = idx;

		if (mono_color_index >= 0) {
			int lo = clamp((idx & 0x0F) + color_shift, 0, 15);
			final_idx = (mono_color_index & 0xF0) | lo;
		} else if (selected_blink_slot >= 0 && idx == 249) {
			final_idx = 249 + clamp(selected_blink_slot, 0, 5);
		} else if (color_shift != 0) {
			int hi = idx & 0xF0;
			int lo = clamp((idx & 0x0F) + color_shift, 0, 15);
			final_idx = hi | lo;
		}

		vec3 rgb = texelFetch(palette_lut, ivec2(final_idx, 0), 0).rgb;
		COLOR = vec4(rgb, 1.0);
	}
}
