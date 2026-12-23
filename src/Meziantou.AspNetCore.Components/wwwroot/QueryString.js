/**
 * Returns the current URL. It is not the URL of the NavigationManager after a call to updateQueryString.
 * @returns {string}
 */
export function getUrl() {
    return location.href;
}

/**
 * Replaces the values of some parameters of the query string, without adding an entry to the history. The other parameters are kept.
 * @param {{ name: string, values: string[] }[]} parameters The parameters to replace. A parameter without values is removed.
 */
export function updateQueryString(parameters) {
    // The names of the parameters are case-insensitive, as for [SupplyParameterFromQuery]
    const pendingParameters = new Map(parameters.map(parameter => [parameter.name.toLowerCase(), parameter]));
    const updatedNames = new Set(pendingParameters.keys());

    const url = new URL(location.href);
    /** @type {string[]} */
    const query = [];
    const append = (/** @type {string} */ name, /** @type {string} */ value) => query.push(`${encodeURIComponent(name)}=${encodeURIComponent(value)}`);
    const appendParameter = (/** @type {{ name: string, values: string[] }} */ parameter) => parameter.values.forEach(value => append(parameter.name, value));
    for (const [name, value] of url.searchParams) {
        const key = name.toLowerCase();
        if (!updatedNames.has(key)) {
            append(name, value);
            continue;
        }

        // The new values are at the position of the first previous value
        const parameter = pendingParameters.get(key);
        if (parameter) {
            pendingParameters.delete(key);
            appendParameter(parameter);
        }
    }

    pendingParameters.forEach(appendParameter);
    url.search = query.join('&');

    // Keep the state of the entry: Blazor stores the state of the navigation in it
    history.replaceState(history.state, "", url.href);
}
