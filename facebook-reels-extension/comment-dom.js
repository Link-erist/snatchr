globalThis.snatchrCommentDom = (() => {
    const visible = node => Boolean(node?.getClientRects().length && getComputedStyle(node).visibility === 'visible' &&
        !node.closest('[hidden], [aria-hidden="true"]'));
    const emoji = /^(?:[\p{Extended_Pictographic}\p{Regional_Indicator}\p{Emoji_Modifier}\uFE0F\u200D]|[0-9#*]\uFE0F?\u20E3|[\u{E0020}-\u{E007F}])+$/u;

    function text(node, omit = []) {
        if (!node) return '';
        const excluded = new Set(omit);
        if (!excluded.size && node.tagName !== 'IMG' && !node.querySelector('img[alt]')) return node.innerText.trim();
        function walk(child) {
            if (child.nodeType === Node.TEXT_NODE) return child.data;
            if (child.nodeType !== Node.ELEMENT_NODE || excluded.has(child) || !visible(child)) return '';
            if (child.tagName === 'IMG') {
                const alt = child.getAttribute('alt')?.trim() || '';
                return emoji.test(alt) ? alt : '';
            }
            if (child.tagName === 'BR') return '\n';
            const content = [...child.childNodes].map(walk).join('');
            return /^(?:block|list-item|flow-root|flex|grid|table)$/.test(getComputedStyle(child).display)
                ? '\n' + content + '\n' : content;
        }
        return walk(node).split('\n').map(line => line.replace(/[ \t]+/g, ' ').trim()).join('\n')
            .replace(/\n{3,}/g, '\n\n').trim();
    }

    return { visible, text };
})();
