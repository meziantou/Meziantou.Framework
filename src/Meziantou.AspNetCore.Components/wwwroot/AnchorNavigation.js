/**
 * Scrolls to the element identified by the fragment of a URL.
 * @param {string} fragment The fragment as it is in the URL, without the leading #.
 */
export function blazorScrollToId(fragment) {
    // https://html.spec.whatwg.org/multipage/browsing-the-web.html#find-a-potential-indicated-element
    // The fragment is tried first, then the decoded one: the browser encodes the spaces and the non-ASCII characters
    const element = document.getElementById(fragment) ?? document.getElementById(decodeFragment(fragment));
    element?.scrollIntoView({
        behavior: "smooth",
        block: "start",
        inline: "nearest"
    });
}

/**
 * Decodes the encoded characters. Unlike decodeURIComponent, a % that is not followed by two hexadecimal digits is kept,
 * and the bytes that are not valid in UTF-8 are replaced.
 * @param {string} fragment
 * @returns {string}
 */
function decodeFragment(fragment) {
    const decoder = new TextDecoder("utf-8", { ignoreBOM: true });
    return fragment.replace(/(?:%[0-9a-f]{2})+/gi, bytes => decoder.decode(Uint8Array.from(bytes.slice(1).split("%"), byte => parseInt(byte, 16))));
}
