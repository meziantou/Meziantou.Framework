class MyElement extends HTMLElement {
  connectedCallback() { this.attachShadow({ mode: 'open' }).innerHTML = '<slot></slot><style>:host { color: red }</style>'; }
  static get observedAttributes() { return ['a']; }
  attributeChangedCallback(name, oldValue, newValue) { this.dataset.changed = newValue; }
}
customElements.define('my-element', MyElement);
const element = document.createElement('my-element');
element.setAttribute('a', '1');
document.body.append(element);
element.append(document.getElementById('tpl').content.cloneNode(true));
document.title = element.shadowRoot.innerHTML + getComputedStyle(element).color;
