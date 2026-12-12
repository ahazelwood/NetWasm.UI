// Tokenizes .nwui snippets with the real HTML and C# grammars (from tm-grammars) and checks the scopes.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import vsctm from 'vscode-textmate';
import oniguruma from 'vscode-oniguruma';

const require = createRequire(import.meta.url);
const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, '..', '..', '..');

const grammars = {
  'text.html.nwui': join(here, '..', 'syntaxes', 'nwui.tmLanguage.json'),
  'text.html.basic': require.resolve('tm-grammars/grammars/html.json'),
  'source.cs': require.resolve('tm-grammars/grammars/csharp.json'),
};

const wasm = readFileSync(require.resolve('vscode-oniguruma/release/onig.wasm')).buffer;
const onig = oniguruma.loadWASM(wasm).then(() => ({
  createOnigScanner: (sources) => new oniguruma.OnigScanner(sources),
  createOnigString: (s) => new oniguruma.OnigString(s),
}));

const registry = new vsctm.Registry({
  onigLib: onig,
  loadGrammar: async (scope) => {
    const path = grammars[scope];
    return path ? vsctm.parseRawGrammar(readFileSync(path, 'utf8'), path) : null;
  },
});

const grammar = await registry.loadGrammar('text.html.nwui');

/** Returns [text, scopes] for every token of the snippet. */
function tokenize(source) {
  const tokens = [];
  let stack = vsctm.INITIAL;
  for (const line of source.split('\n')) {
    const r = grammar.tokenizeLine(line, stack);
    for (const t of r.tokens) {
      tokens.push([line.substring(t.startIndex, t.endIndex), t.scopes]);
    }
    stack = r.ruleStack;
  }
  return tokens;
}

/** Asserts that the first token whose text is `text` (after `after`, if given) has a scope containing `scope`. */
function expectScope(tokens, text, scope, after) {
  let start = 0;
  if (after) {
    start = tokens.findIndex(([t]) => t.trim() === after) + 1;
    assert.ok(start > 0, `no token '${after}'`);
  }
  const token = tokens.slice(start).find(([t]) => t.trim() === text);
  assert.ok(token, `no token '${text}' in ${JSON.stringify(tokens.map(([t]) => t))}`);
  assert.ok(
    token[1].some((s) => s.includes(scope)),
    `'${text}' has ${JSON.stringify(token[1])}, expected '${scope}'`);
}

function expectNoScope(tokens, text, scope) {
  const token = tokens.find(([t]) => t.trim() === text);
  assert.ok(token, `no token '${text}'`);
  assert.ok(!token[1].some((s) => s.includes(scope)), `'${text}' should not have '${scope}': ${JSON.stringify(token[1])}`);
}

test('html stays html', () => {
  const t = tokenize('<div class="x">Hi &amp; bye <!-- c --></div>');
  expectScope(t, 'div', 'entity.name.tag.html');
  expectScope(t, 'class', 'entity.other.attribute-name');
  expectScope(t, 'amp', 'constant.character.entity');
  expectScope(t, 'c', 'comment.block.html');
});

test('razor comments and @@ escapes', () => {
  const t = tokenize('<p>@* note *@ me@example.com @@home</p>');
  expectScope(t, 'note', 'comment.block.nwui');
  expectScope(t, '@@', 'constant.character.escape.nwui');
  expectNoScope(t, 'me@example.com', 'source.cs');
});

test('implicit and explicit expressions in text', () => {
  const t = tokenize('<p>Hello @user.Name! @(count.Value * 2) @Items[0].Title</p>');
  expectScope(t, 'user', 'source.cs');
  expectScope(t, 'Name', 'source.cs');
  expectNoScope(t, '!', 'source.cs');
  expectScope(t, '*', 'keyword.operator.arithmetic.cs');
  expectScope(t, 'Title', 'source.cs');
});

test('expressions inside html attribute values', () => {
  const t = tokenize('<p title="Count is @count.Value" data-x="@(a ? "b" : "c")">x</p>');
  expectScope(t, 'count', 'source.cs', 'Count is');
  expectScope(t, '?', 'keyword.operator.conditional');
  expectScope(t, 'b', 'string.quoted.double.cs');
});

test('directive attributes are C#', () => {
  const t = tokenize('<button @onclick="() => count.Value++" @onclick:preventDefault @ref="button">+</button>');
  expectScope(t, 'onclick', 'entity.other.attribute-name.directive.nwui');
  expectScope(t, '=>', 'source.cs');
  expectScope(t, '++', 'keyword.operator.increment.cs');
  expectScope(t, 'preventDefault', 'entity.other.attribute-name.modifier.nwui');
  expectScope(t, 'button', 'source.cs', 'ref');
  expectScope(tokenize('<div @ontouchstart="Start" @ontouchstart:passive></div>'), 'passive', 'entity.other.attribute-name.modifier.nwui');
});

test('animate-exit after a block header', () => {
  const t = tokenize('<ul>\n    @foreach (var t in Toasts) animate-exit {\n        <li>@t</li>\n    }\n    @if (open) animate-exit {\n        <p>x</p>\n    }\n</ul>');
  expectScope(t, 'animate-exit', 'keyword.other.animate-exit.nwui');
  expectScope(t, '{', 'punctuation.section.block.begin.nwui');
  expectScope(t, 'li', 'entity.name.tag.html');
});

test('control flow', () => {
  const t = tokenize([
    '<div>',
    '    @if (Level.Value > 3) {',
    '        <em>hot</em>',
    '    } else if (x) {',
    '        <i>x</i>',
    '    } else {',
    '    }',
    '    @foreach (var item in Items) {',
    '        <li @key="item.Id">@item.Title</li>',
    '    }',
    '</div>',
  ].join('\n'));
  expectScope(t, 'if', 'keyword.control.conditional.if.cs');
  expectScope(t, '>', 'keyword.operator.relational.cs', 'Value');
  expectScope(t, 'em', 'entity.name.tag.html');
  expectScope(t, 'else', 'keyword.control.conditional.else.cs');
  expectScope(t, 'foreach', 'keyword.control.loop.foreach.cs');
  expectScope(t, 'var', 'storage.type.var.cs');
  expectScope(t, 'in', 'keyword.control.loop.in.cs');
  expectScope(t, 'li', 'entity.name.tag.html');
  expectScope(t, 'Title', 'source.cs');
});

test('@switch blocks: header, labels, when, break and the closing brace', () => {
  const t = tokenize([
    '<div>',
    '    @switch (status.Value) animate-exit {',
    '        case Status.Draft:',
    '            <span>Draft</span>',
    '        case { Length: 2 } or global::X.Y when retries.Value > 3:',
    '            <b>x</b>',
    '        case 0: break;',
    '        default   :',
    '            <span>@status</span>',
    '    }',
    '    <p>case closed: after</p>',
    '</div>',
  ].join('\n'));
  expectScope(t, 'switch', 'keyword.control.conditional.switch.cs');
  expectScope(t, 'status', 'source.cs');
  expectScope(t, 'animate-exit', 'keyword.other.animate-exit.nwui');
  expectScope(t, 'case', 'keyword.control.conditional.case.cs');
  expectScope(t, 'Draft', 'source.cs');
  expectScope(t, 'span', 'entity.name.tag.html');
  expectScope(t, 'Length', 'source.cs');
  expectScope(t, '2', 'constant.numeric', 'Length');
  expectScope(t, 'or', 'keyword.operator.expression.pattern.combinator.or.cs');
  expectScope(t, '::', 'punctuation.separator.coloncolon.cs');
  expectScope(t, 'when', 'keyword.control.conditional.when.cs');
  expectScope(t, '>', 'keyword.operator.relational.cs', 'retries');
  expectScope(t, 'break', 'keyword.control.flow.break.cs');
  expectScope(t, 'default', 'keyword.control.conditional.default.cs');
  expectScope(t, ':', 'punctuation.separator.colon.cs', 'default');
  expectScope(t, '}', 'punctuation.section.block.end.nwui', 'default');
  // After the block, and in text inside a case's element, prose stays text.
  expectNoScope(t, 'case closed: after', 'keyword');
  const nested = tokenize('<div>\n    @switch (n) {\n        case 1: <p>default: x</p>\n    }\n</div>');
  expectNoScope(nested, 'default: x', 'keyword');
});

test('one-line @switch, @case and @default', () => {
  const t = tokenize('<p>@switch (n) { case 1: One case 2: Two default: Many }</p>');
  expectScope(t, 'switch', 'keyword.control.conditional.switch.cs');
  expectScope(t, 'case', 'keyword.control.conditional.case.cs');
  expectScope(t, '1', 'constant.numeric');
  expectScope(t, 'p', 'entity.name.tag.html', '</');
  const at = tokenize('<p>@switch (n) { @case 1: One @default: Many }</p>');
  expectScope(at, 'default', 'keyword.control.conditional.default.cs');
  // An @if body is not a switch, even when it starts on its own line with words that look like a label.
  expectNoScope(tokenize('<div>\n    @if (x) {\n        case closed: done\n    }\n</div>'), 'case closed: done', 'keyword');
});

/** The texts of the tokens highlighted as a switch label keyword or as `break`. */
function labelKeywords(tokens) {
  return tokens
    .filter(([, scopes]) => scopes.some((s) => /keyword\.control\.(conditional\.(case|default)|flow\.break)\.cs/.test(s)))
    .map(([text]) => text.trim());
}

test('labels are highlighted only in a @switch, not after the { of other blocks', () => {
  const t = tokenize([
    '<p>@if (x) { default: none }</p>',
    '<ul>@foreach (var i in Items) { case 1: x }</ul>',
    '<i>@render(Header) { default: y }</i>',
    '<p>@if (x) {',
    '    case 2: z',
    '}</p>',
  ].join('\n'));
  assert.deepEqual(labelKeywords(t), []);
  expectScope(t, '{', 'punctuation.section.block.begin.nwui');
  // A one-line @switch keeps its first label, and a multi-line one its labels, but not one after an inner @if's '{'.
  assert.deepEqual(labelKeywords(tokenize('<p>@switch (n) { case 1: One default: Many }</p>')), ['case']);
  assert.deepEqual(labelKeywords(tokenize([
    '<div>',
    '    @switch (n) {',
    '        case 1:',
    '            <p>@if (a) { default: none }</p>',
    '        case 2: <i>two</i>',
    '    }',
    '</div>',
  ].join('\n'))), ['case', 'case']);
});

test('a multi-line @switch block always ends', () => {
  // The '}' closes the last case's line: the block ends at the next line that isn't indented more than '@switch'.
  const onCaseLine = tokenize([
    '<div>',
    '    @switch (n) {',
    '        case 1: <b>one</b>',
    '        default: <i>other</i> }',
    '    <p>after</p>',
    '    case 2: after',
    '    default: after',
    '    break;',
    '</div>',
  ].join('\n'));
  assert.deepEqual(labelKeywords(onCaseLine), ['case', 'default']);
  // Spaces before '@switch', a tab before its '}'.
  const mixed = tokenize('<div>\n    @switch (n) {\n        case 1: <b>one</b>\n\t}\ncase 2: after\n</div>');
  assert.deepEqual(labelKeywords(mixed), ['case']);
  expectScope(mixed, '}', 'punctuation.section.block.end.nwui');
  // Labels and comments at the same indent as '@switch' keep the block open; a nested block's '}' does too.
  const flat = tokenize([
    '<div>',
    '    @switch (n) {',
    '    case 1:',
    '        <div>',
    '            @if (a) {',
    '                <b>x</b>',
    '            }',
    '        </div>',
    '    @* the rest *@',
    '    default:',
    '        <i>other</i>',
    '    }',
    '    <p>x</p>',
    'case 3: after',
    '</div>',
  ].join('\n'));
  assert.deepEqual(labelKeywords(flat), ['case', 'default']);
});

test('a @switch at column 0 keeps its header and ends at its }', () => {
  const t = tokenize('<div>\n@switch (n) {\ncase 1:\n    <b>one</b>\n}\n<p>after</p>\ncase 2: after\n</div>');
  expectScope(t, '@', 'keyword.control.nwui');
  expectScope(t, 'switch', 'keyword.control.conditional.switch.cs');
  expectScope(t, 'n', 'source.cs');
  expectScope(t, '{', 'punctuation.section.block.begin.nwui');
  expectScope(t, '}', 'punctuation.section.block.end.nwui');
  assert.deepEqual(labelKeywords(t), ['case']);
});

test('@event, @attributes and @render fallback blocks', () => {
  const t = tokenize('@event Action<string> Pick;\n<div @attributes="Rest"><i>@render(Header) { <h3>Untitled</h3> }</i></div>');
  expectScope(t, 'event', 'keyword.control.nwui.directive');
  expectScope(t, 'Action', 'entity.name.type');
  expectScope(t, 'Pick', 'entity.name.variable.event.cs');
  expectScope(t, 'attributes', 'entity.other.attribute-name.directive.nwui');
  expectScope(t, 'Rest', 'source.cs');
  expectScope(t, '{', 'punctuation.section.block.begin.nwui', ')');
  expectScope(t, 'h3', 'entity.name.tag.html');
});

test('components, props and slots', () => {
  const t = tokenize('<Card Title="Hi @name.Value" Open><template slot="Header">h</template>@render(ChildContent)</Card>');
  expectScope(t, 'Card', 'entity.name.type.class.component.nwui');
  expectScope(t, 'Title', 'entity.other.attribute-name');
  expectScope(t, 'name', 'source.cs');
  expectScope(t, 'Open', 'entity.other.attribute-name');
  expectScope(t, 'template', 'entity.name.tag.html');
  expectScope(t, 'render', 'keyword.control.nwui.directive');
  expectScope(t, 'ChildContent', 'source.cs');
});

test('generic components: @typeparam, @bind-Prop and context slots', () => {
  const t = tokenize([
    '@typeparam TItem where TItem : notnull',
    '<Select TItem="Fruit" @bind-Selected="choice"><template slot="Row" context="item">@item.Name</template></Select>',
  ].join('\n'));
  expectScope(t, 'typeparam', 'keyword.control.nwui.directive');
  expectScope(t, 'TItem', 'entity.name.type.type-parameter');
  expectScope(t, 'where', 'storage.modifier');
  expectScope(t, 'bind-Selected', 'entity.other.attribute-name.directive.nwui');
  expectScope(t, 'choice', 'source.cs');
  expectScope(t, 'context', 'entity.other.attribute-name');
});

test('top-level directives and @code', () => {
  const t = tokenize([
    '@using NetWasm.UI.Dom',
    '@namespace My.App',
    '<b>@Level</b>',
    '@prop IReadOnlyList<string> Tags = new string[0];',
    '@inject IWeatherApi Weather',
    '@code {',
    '    private readonly Signal<int> count = new(0);',
    '    public void Bump() { if (count.Value > 0) { count.Value++; } }',
    '}',
    '<p>after</p>',
  ].join('\n'));
  expectScope(t, 'using', 'keyword.control.nwui.directive');
  expectScope(t, 'NetWasm.UI.Dom', 'entity.name.type.namespace');
  expectScope(t, 'prop', 'keyword.control.nwui.directive');
  expectScope(t, 'IReadOnlyList', 'entity.name.type');
  expectScope(t, 'Tags', 'entity.name.variable.property');
  expectScope(t, 'new', 'keyword.operator.expression.new.cs', 'Tags');
  expectScope(t, 'inject', 'keyword.control.nwui.directive');
  expectScope(t, 'IWeatherApi', 'entity.name.type');
  expectScope(t, 'Weather', 'entity.name.variable.property');
  expectScope(t, 'readonly', 'storage.modifier');
  expectScope(t, 'Bump', 'entity.name.function');
  expectScope(t, 'p', 'entity.name.tag.html');
  expectNoScope(t, 'after', 'source.cs');
});

test('every .nwui file in the repo tokenizes and leaves C# mode at the end', () => {
  const files = [];
  const walk = (dir) => {
    for (const name of readdirSync(dir)) {
      if (['node_modules', 'bin', 'obj', '.git'].includes(name)) continue;
      const path = join(dir, name);
      if (statSync(path).isDirectory()) walk(path);
      else if (name.endsWith('.nwui')) files.push(path);
    }
  };
  walk(repoRoot);
  assert.ok(files.length >= 5, `found ${files.length} .nwui files`);
  for (const file of files) {
    const t = tokenize(readFileSync(file, 'utf8').replace(/\r/g, '').trimEnd() + '\n<z>end</z>');
    const end = t.findLast(([text]) => text === 'end');
    assert.deepEqual(end[1], ['text.html.nwui'], `${file}: ${JSON.stringify(end[1])}`);
  }
});
