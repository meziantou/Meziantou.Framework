attribute vec2 a_vertex; attribute vec2 a_tex; varying vec2 v_tex; void main(){ gl_Position=vec4(a_vertex,0.0,1.0); v_tex=a_tex; }
---
precision mediump float; uniform sampler2D u_image; varying vec2 v_tex; void main(){ gl_FragColor = texture2D(u_image, v_tex); }
