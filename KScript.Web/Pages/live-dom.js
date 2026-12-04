// Keep DOM identity across component updates. Model forms own their control state
// and transfer it to the freshly rendered form before reconciliation.
const liveDom = (() => {
  const key = node => node.nodeType === Node.ELEMENT_NODE && (node.getAttribute("data-ks-live-key") || node.id) || null;

  function compatible(current, next) {
    return current.nodeType === next.nodeType &&
      current.nodeName === next.nodeName && current.namespaceURI === next.namespaceURI &&
      (current.nodeType !== Node.ELEMENT_NODE ||
        current.getAttribute("is") === next.getAttribute("is") &&
        !next.hasAttribute("data-ks-live-replace") && !next.hasAttribute("data-ks-model-form"));
  }

  // Classes the runtime puts on for a while (dragging, drag-settled) survive a redraw until it takes them off.
  const held = new WeakMap();
  function hold(el, name, on) {
    if (!el) return;
    let names = held.get(el);
    if (on) {
      if (!names) held.set(el, names = new Set());
      names.add(name);
      el.classList.add(name);
    } else {
      names?.delete(name);
      el.classList.remove(name);
    }
  }

  function attributes(current, next) {
    for (const attr of Array.from(current.attributes))
      if (!next.hasAttributeNS(attr.namespaceURI, attr.localName))
        current.removeAttributeNS(attr.namespaceURI, attr.localName);
    for (const attr of next.attributes)
      if (current.getAttributeNS(attr.namespaceURI, attr.localName) !== attr.value)
        current.setAttributeNS(attr.namespaceURI, attr.name, attr.value);
    const kept = held.get(current);
    if (kept?.size) current.classList.add(...kept);
  }

  function children(current, next) {
    const keyed = new Map();
    const unkeyed = [];
    for (const child of current.childNodes) {
      const id = key(child);
      if (id) keyed.set(id, keyed.has(id) ? null : child);
      else unkeyed.push(child);
    }
    let unkeyedIndex = 0;
    let position = current.firstChild;
    const replacements = Array.from(next.childNodes);
    // Unkeyed nodes pair up in order. When the next old node can't become the new one, it was either
    // removed (a later old node fits, and nothing new still wants this one: drop the ones in between)
    // or the new node was inserted (keep the old node for a later new one). Pairing by position alone
    // would let one node that an @if took away shift every sibling after it into a fresh copy.
    function unkeyedFor(replacement, at) {
      const candidate = unkeyed[unkeyedIndex];
      if (!candidate || compatible(candidate, replacement)) {
        unkeyedIndex++;
        return candidate;
      }
      const wanted = replacements.slice(at + 1).some(later => !key(later) && compatible(candidate, later));
      if (wanted) return null;
      for (let later = unkeyedIndex + 1; later < unkeyed.length; later++) {
        if (!compatible(unkeyed[later], replacement)) continue;
        for (; unkeyedIndex < later; unkeyedIndex++) {
          const gone = unkeyed[unkeyedIndex];
          if (gone === position) position = gone.nextSibling;
          gone.remove();
        }
        unkeyedIndex++;
        return unkeyed[later];
      }
      unkeyedIndex++;
      return candidate;
    }
    for (let at = 0; at < replacements.length; at++) {
      const replacement = replacements[at];
      const id = key(replacement);
      const original = id ? keyed.get(id) : unkeyedFor(replacement, at);
      if (id) keyed.delete(id);
      if (original && compatible(original, replacement)) {
        if (original !== position) current.insertBefore(original, position);
        if (!(original.nodeType === Node.ELEMENT_NODE && original.hasAttribute("data-ks-live") &&
              replacement.hasAttribute("data-ks-live"))) update(original, replacement);
        position = original.nextSibling;
      } else {
        current.insertBefore(replacement, position);
        if (original) {
          if (original === position) position = original.nextSibling;
          original.remove();
        }
      }
    }
    while (position) {
      const next = position.nextSibling;
      position.remove();
      position = next;
    }
  }

  function update(current, next) {
    if (current.nodeType !== Node.ELEMENT_NODE) {
      if (current.nodeValue !== next.nodeValue) current.nodeValue = next.nodeValue;
      return;
    }
    if (current.hasAttribute("data-ks-live-ignore") && next.hasAttribute("data-ks-live-ignore")) return;
    attributes(current, next);
    if (next instanceof HTMLTemplateElement) {
      children(livePortals.content(current), next.content);
      return;
    }
    const selection = next instanceof HTMLSelectElement
      ? Array.from(next.options, option => option.selected) : null;
    children(current, next);
    if (selection) {
      if (current.multiple) {
        for (let i = 0; i < selection.length; i++) current.options[i].selected = selection[i];
      } else current.selectedIndex = selection.indexOf(true);
    }
    if (next instanceof HTMLInputElement) {
      current.checked = next.checked;
      if (next.type !== "file" && current.value !== next.value) current.value = next.value;
    }
    if (next instanceof HTMLTextAreaElement && current.value !== next.value) current.value = next.value;
  }

  const morph = function (current, next) {
    if (!compatible(current, next)) {
      current.replaceWith(next);
      return next;
    }
    update(current, next);
    return current;
  };
  morph.hold = hold;
  return morph;
})();
