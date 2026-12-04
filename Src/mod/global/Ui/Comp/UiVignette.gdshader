shader_type canvas_item;

uniform vec4 tint : source_color = vec4(0.03, 0.02, 0.07, 1.0);
uniform float strength : hint_range(0.0, 1.0) = 0.42;
uniform float softness : hint_range(0.1, 1.0) = 0.55;

void fragment() {
	vec2 centered = UV - vec2(0.5);
	float dist = length(centered) * 1.41421356;
	float edge = smoothstep(1.0 - softness, 1.05, dist);
	COLOR = vec4(tint.rgb, tint.a * edge * strength);
}
