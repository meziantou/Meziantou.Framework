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
 * @param {string} fragment
 * @returns {string}
 */
function decodeFragment(fragment) {
    try {
        return decodeURIComponent(fragment);
    } catch {
        // The fragment contains a % that is not an encoded character
        return fragment;
    }
}
