/// <reference path="../ts-types/blazor.d.ts" />

/**
 *
 * @param {HTMLElement} lastIndicator
 * @param {DotNet.DotNetObject} instance
 * @returns {{ dispose: () => void, onNewItems: () => void, onLoadFailed: () => void }}
 */
export function initialize(lastIndicator, instance) {
    // The root is the viewport, even if the list is in a scrollable container: the containers clip the indicator, so it
    // is visible only when the user reaches the end of the list in all of them. A container must not be the root, as it
    // cannot be found reliably: many elements have a value of overflow other than visible and do not scroll (hidden, clip,
    // or auto without a size limit). They grow with their content, so the end of the list is always visible in them.
    const options = {
        root: null,
        rootMargin: '0px',
        threshold: 0,
    };
    if (isValidTableElement(lastIndicator.parentElement)) {
        lastIndicator.style.display = 'table-row';
    }

    let ignoreUntilHidden = false;
    const observer = new IntersectionObserver(async (entries) => {
        // The entries are in chronological order, and only the last one is the current state
        const isVisible = entries[entries.length - 1].isIntersecting;
        if (!isVisible) {
            ignoreUntilHidden = false;
        } else if (!ignoreUntilHidden) {
            observer.unobserve(lastIndicator);
            await instance.invokeMethodAsync("LoadMoreItems");
        }
    }, options);

    /**
     * The observer reports the current state of an element when it starts to observe it.
     * @param {boolean} waitUntilHidden
     */
    function observe(waitUntilHidden) {
        ignoreUntilHidden = waitUntilHidden;
        observer.unobserve(lastIndicator);
        observer.observe(lastIndicator);
    }

    observe(false);
    return {
        dispose: () => observer.disconnect(),
        onNewItems: () => observe(false),
        onLoadFailed: () => observe(true),
    };
}

/**
 * @param {HTMLElement | null} element
 * @returns {boolean}
 */
function isValidTableElement(element) {
    if (element === null) {
        return false;
    }
    // Use the computed style: element.style only exposes the inline attribute, so a table styled by a
    // stylesheet would not be detected.
    const display = getComputedStyle(element).display;
    return (element instanceof HTMLTableElement && (display === '' || display === 'table'))
        || (element instanceof HTMLTableSectionElement && (display === '' || display === 'table-row-group'));
}
