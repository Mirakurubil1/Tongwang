"use strict";

function messageBubble(source) {
  const bubble = document.createElement("div");
  bubble.className = "bubble";
  let paragraph = null;
  let list = null;
  let code = null;
  let fence = "";

  function appendInline(node, text) {
    const tokens = /\\([\\`*_{}\[\]()#+.!>~-])|(?<!`)(`+)(?!`)(.+?)(?<!`)\2(?!`)|(\*\*|(?<!\w)__)(?!\s)(.+?)(?<!\s)\4|((?<!\*)\*(?!\*)|(?<!\w)_(?!_))(?!\s)(.+?)(?<!\s)\6/gu;
    let start = 0;
    for (const match of text.matchAll(tokens)) {
      node.append(text.slice(start, match.index));
      if (match[1]) node.append(match[1]);
      else {
        const span = document.createElement(match[2] ? "code" : match[4] ? "strong" : "em");
        if (match[2]) span.textContent = match[3];
        else appendInline(span, match[5] || match[7]);
        node.append(span);
      }
      start = match.index + match[0].length;
    }
    node.append(text.slice(start));
  }

  for (const line of source.replace(/\r\n?/g, "\n").split("\n")) {
    const marker = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(line);
    if (code) {
      if (marker && marker[1][0] === fence[0] && marker[1].length >= fence.length && !marker[2].trim()) {
        code = null;
      } else {
        if (code.hasChildNodes()) code.append("\n");
        code.append(document.createTextNode(line));
      }
      continue;
    }
    if (marker) {
      fence = marker[1];
      code = document.createElement("code");
      const pre = document.createElement("pre");
      pre.append(code);
      bubble.append(pre);
      list = paragraph = null;
      continue;
    }
    if (!line.trim()) {
      list = paragraph = null;
      continue;
    }
    const item = /^( *)([-+*]|\d{1,9}[.)])[ \t]+(.*)$/.exec(line);
    if (item) {
      const tag = /^\d/.test(item[2]) ? "ol" : "ul";
      if (!list || list.localName !== tag) {
        list = document.createElement(tag);
        bubble.append(list);
      }
      const li = document.createElement("li");
      if (tag === "ol") li.value = parseInt(item[2], 10);
      if (item[1].length) li.style.marginInlineStart = Math.min(8, item[1].length) * 0.5 + "em";
      appendInline(li, item[3]);
      list.append(li);
      paragraph = null;
      continue;
    }
    list = null;
    const heading = /^ *(#{1,6})[ \t]+(.+)$/.exec(line);
    if (heading) {
      const title = document.createElement("h" + heading[1].length);
      appendInline(title, heading[2]);
      bubble.append(title);
      paragraph = null;
      continue;
    }
    const quote = /^ *>[ \t]?/.exec(line);
    const tag = quote ? "blockquote" : "p";
    if (!paragraph || paragraph.localName !== tag) {
      paragraph = document.createElement(tag);
      bubble.append(paragraph);
    } else paragraph.append("\n");
    appendInline(paragraph, line.slice(quote ? quote[0].length : 0));
  }
  return bubble;
}
