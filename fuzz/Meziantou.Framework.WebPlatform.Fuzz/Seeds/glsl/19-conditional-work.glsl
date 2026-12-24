#version 300 es
in vec4 a;
void main() { gl_Position = a; }

---
#version 300 es
precision highp float;
uniform float u;
out vec4 o;
float noise(float x) { return fract(sin(x * 12.9898) * 43758.5453) + fract(sin(x * 78.233) * 43758.5453) + fract(sin(x * 39.425) * 43758.5453) + fract(sin(x * 94.673) * 43758.5453); }
float early(float x) {
    if (x < 0.5) return x;
    if (x > 2.0) discard;
    return noise(x) + noise(x + 1.0) + noise(x + 2.0) + noise(x + 3.0) + sin(x) * cos(x) + sin(x * 2.0) * cos(x * 2.0) + sin(x * 3.0) * cos(x * 3.0) + sin(x * 4.0) * cos(x * 4.0) + sin(x * 5.0) * cos(x * 5.0);
}
void main() {
    float x = gl_FragCoord.x + u;
    for (int i = 0; i < 20; i++) {
        if (x < 1.0) { x += 0.1; continue; }
        x = i > 10 ? early(x) : x * 0.5 + sin(x) * cos(x) + sin(x * 2.0) * cos(x * 2.0) + sin(x * 3.0) * cos(x * 3.0) + sin(x * 4.0) * cos(x * 4.0) + sin(x * 5.0) * cos(x * 5.0);
        switch (i % 4) {
            case 0: x += 0.1;
            case 1: x = sin(x) + cos(x) + sin(x * 2.0) + cos(x * 2.0) + sin(x * 3.0) + cos(x * 3.0) + sin(x * 4.0) + cos(x * 4.0) + sin(x * 5.0) + cos(x * 5.0); if (x > 1.5) break; x += early(x); break;
            case 2: break;
            default: x = abs(x);
        }
        if (x > 1.0 && early(x) + early(x + 1.0) + early(x + 2.0) > 3.0 || x == 0.25) break;
    }
    o = vec4(x);
}
