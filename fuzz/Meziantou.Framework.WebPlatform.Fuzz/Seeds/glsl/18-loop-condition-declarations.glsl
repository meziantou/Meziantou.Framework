#version 300 es
precision highp float;
out vec4 o;
void main() {
    int i = 0;
    while (bool b = i < 3) { i++; b = false; }
    for (int j = 0; bool c = j < 5; c ? j++ : j--) { if (j == 1) continue; i += j; }
    for (; const bool d = true;) { if (d) break; }
    o = vec4(float(i));
}
