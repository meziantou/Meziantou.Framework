void main() { gl_Position = vec4(0); }
---
precision mediump float; uniform int i; uniform float a[2]; void main() { gl_FragColor = vec4(a[i], vec3(1)[i], 0, 1); }
