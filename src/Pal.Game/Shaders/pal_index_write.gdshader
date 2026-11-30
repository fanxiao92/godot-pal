// Route C indexed sprite/tile write shader: reads RG8 (R = 8-bit palette index, G = alpha),
// discards transparent pixels, applies optional low-nibble battle color_shift, and writes raw
// 8-bit palette index to R channel for downstream 256x1 LUT lookup.
shader_type canvas_item;
render_mode blend_disabled;

uniform int color_shift = 0;

void fragment() {
	vec4 raw = texture(TEXTURE, UV);
	if (raw.g < 0.5) {
		discard;
	}
	int idx = int(round(raw.r * 255.0));
	int hi = idx & 0xF0;
	int lo = clamp((idx & 0x0F) + color_shift, 0, 15);
	int shifted = hi | lo;
	COLOR = vec4(float(shifted) / 255.0, 0.0, 0.0, 1.0);
}
