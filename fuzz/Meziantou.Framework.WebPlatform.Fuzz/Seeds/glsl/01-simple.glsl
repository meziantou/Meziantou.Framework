attribute vec2 p; void main() { gl_Position = vec4(p, 0, 1); }
---
void main() { gl_FragColor = vec4(1, 0, 0, 1); }
