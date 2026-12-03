uniform vec4 u[4];
void main() { vec4 s = vec4(0); for (int i = 0; i < 4; i++) s += u[i]; gl_Position = s; }
---
precision mediump float;
struct Light { vec3 color; float intensity[2]; };
uniform Light lights[2];
uniform Light single;
uniform float values[3];
uniform mat2 m;
uniform bool flag;
uniform sampler2D tex;
void main() { gl_FragColor = vec4(lights[1].color * lights[0].intensity[1] * single.intensity[0], values[2]) + texture2D(tex, vec2(0)) + vec4(m[0], 0, 0) * float(flag); }
