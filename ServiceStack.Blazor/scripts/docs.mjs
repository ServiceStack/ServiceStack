// Generates the Markdown docs included in the ServiceStack.Blazor NuGet package, which AI Agents read in
// ~/.nuget/packages/servicestack.blazor/<version>/docs
//
//   node scripts/docs.mjs              update everything, needs docs.servicestack.net next to the ServiceStack repo
//   node scripts/docs.mjs --reference  only update the API reference
//
// The guides are from docs.servicestack.net/blazor/. The API reference is from this library's source, so is always accurate.
import fs from 'node:fs'
import path from 'node:path'

const LIB = path.resolve(import.meta.dirname, '../src/ServiceStack.Blazor')
const OUT = path.join(LIB, 'docs')
const SITE = path.resolve(import.meta.dirname, '../../../docs.servicestack.net/MyApp/_pages/blazor')
const URL = 'https://docs.servicestack.net'
const MARKER = '<!-- API reference, generated from the source by scripts/docs.mjs -->'
const referenceOnly = process.argv.includes('--reference')

// Which components are documented on each page, others are listed in other-components.md
const PAGES = {
    'install': [],
    'json-schema': ['AutoQuerySchema', 'AutoForm', 'JsonSchemaForm', 'SchemaFormFields', 'SchemaInput'],
    'autoquerygrid': ['AutoQueryGrid'],
    'datagrid': ['DataGrid', 'Column'],
    'autoform': ['AutoCreateForm', 'AutoEditForm', 'AutoFormFields'],
    'form-inputs': ['TextInput', 'TextAreaInput', 'DateTimeInput', 'SelectInput', 'CheckboxInput', 'DynamicInput', 'LookupInput'],
    'fileinput': ['FileInput'],
    'taginput': ['TagInput'],
    'autocomplete': ['Autocomplete'],
    'modals': ['ModalDialog', 'SlideOver', 'DialogFocus', 'ConfirmDelete', 'EnsureAccess'],
    'navigation': ['Tabs', 'Tab', 'PrimaryButton', 'SecondaryButton', 'TextLink', 'HyperLink', 'Breadcrumbs', 'Breadcrumb', 'NavList', 'NavListItem', 'Icon', 'Heading1'],
    'alerts': ['Alert', 'AlertSuccess', 'ErrorSummary', 'Loading'],
    'formats': ['PreviewFormat', 'HtmlFormat', 'CellFormat'],
    'dark-mode': ['DarkModeToggle', 'DarkModeToggleLite'],
    'config': [],
}
// Only used by other components
const INTERNAL = ['DiscardChanges', 'FilterColumn', 'FilterViews', 'SettingsIcons', 'JsonSchemaNode', 'SchemaModals', 'SchemaLookupPicker', 'DynamicModalLookup', 'ModalLookup', 'LinkButton']

// --- source ----------------------------------------------------------------

const read = file => fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, '').replace(/\r\n/g, '\n')
const cell = s => s.replace(/\s+/g, ' ').trim()
const files = dir => fs.readdirSync(dir, { withFileTypes: true }).flatMap(x => {
    const file = path.join(dir, x.name)
    if (x.isDirectory()) return ['bin', 'obj', 'Bootstrap', 'docs', 'dist', 'plan', 'security'].includes(x.name) ? [] : files(file)
    return /\.(cs|razor)$/i.test(x.name) ? [file] : []
})

/** The value after = up to its ; */
function initializer(s, start) {
    let depth = 0, quote = false
    for (let i = start; i < s.length; i++) {
        const c = s[i]
        if (c === '"' && s[i - 1] !== '\\') quote = !quote
        if (quote) continue
        if ('([{'.includes(c)) depth++
        if (')]}'.includes(c)) depth--
        if (c === ';' && depth === 0) return cell(s.slice(start, i))
    }
}

const docText = s => cell(s.replace(/^\s*\/\/\/ ?/gm, '').match(/<summary>([\s\S]*?)<\/summary>/)?.[1] ?? '')
    .replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&')

const DOC = '((?:[ \\t]*///[^\\n]*\\n)*)'
function parametersOf(s) {
    const to = []
    const re = new RegExp(DOC + '[ \\t]*\\[(CascadingParameter|Parameter)([^\\]]*)\\]\\s*(?:\\[[^\\]]*\\]\\s*)*public\\s+(?:virtual |override |new |required )*([^{;=]+?)\\s+(@?\\w+)\\s*(\\{\\s*get;[^}]*\\}(\\s*=)?|\\{)', 'g')
    for (const m of s.matchAll(re)) {
        if (m[2] === 'CascadingParameter') continue
        const value = m[7] ? initializer(s, m.index + m[0].length) : null
        to.push({
            name: m[5].replace('@', ''), type: cell(m[4]), required: m[3].includes('EditorRequired'), extra: m[3].includes('CaptureUnmatchedValues'),
            value: value && !['default!', 'default', 'null', 'null!', '""'].includes(value) ? value : null, doc: docText(m[1]),
        })
    }
    return to
}

const classes = new Map()
const add = (name, info) => {
    const existing = classes.get(name) ?? { generic: '', base: null, doc: '', params: [] }
    classes.set(name, { ...existing, ...Object.fromEntries(Object.entries(info).filter(([, v]) => v)), params: [...existing.params, ...info.params] })
}
for (const file of files(LIB)) {
    const s = read(file)
    if (file.endsWith('.razor')) {
        const name = path.basename(file, '.razor')
        const inherits = s.match(/^@inherits\s+(\w+)/m)?.[1]
        const typeparams = [...s.matchAll(/^@typeparam\s+(\w+)/gm)].map(x => x[1]).join(', ')
        add(name, { base: inherits, generic: typeparams, params: parametersOf(s), component: true })
        continue
    }
    const decls = [...s.matchAll(new RegExp(DOC + '(?:[ \\t]*\\[[^\\n]*\\]\\n)*public (?:abstract |sealed )?(?:partial )?class (\\w+)(<.*?>(?=\\s|$|:))?(?:\\s*:\\s*(\\w+)(<)?)?', 'gm'))]
    decls.forEach((m, i) => {
        const generic = m[3] ? cell(m[3].replace(/\[[^\]]*\]/g, '')).slice(1, -1).trim() : ''
        const name = m[2]
        // TextInputBase and TextInputBase<TValue> are different classes
        const key = generic && decls.some(x => x[2] === name && !x[3]) ? name + '<>' : name
        add(key, { base: m[4] === name ? name : /^I[A-Z]/.test(m[4] ?? '') ? null : m[4], baseGeneric: !!m[5], generic, doc: docText(m[1]), params: parametersOf(s.slice(m.index, decls[i + 1]?.index)) })
    })
}
for (const name of ['Breadcrumb', 'Column', 'Tab']) classes.get(name).component = true

function componentInfo(name) {
    const info = classes.get(name)
    const params = []
    const visited = new Set()
    for (let key = name; key && classes.has(key) && !visited.has(key);) {
        visited.add(key)
        const type = classes.get(key)
        for (const p of type.params) if (!params.some(x => x.name === p.name)) params.push(p)
        const base = type.base
        key = base && base !== key.replace('<>', '') && type.baseGeneric && classes.has(base + '<>') ? base + '<>' : base
        if (key && visited.has(key)) key = null
    }
    return { ...info, params }
}
const componentNames = [...classes].filter(([, x]) => x.component).map(([name]) => name).filter(x => !x.startsWith('_') && !INTERNAL.includes(x))

const problems = new Set()

// --- API reference ---------------------------------------------------------

function componentReference(name) {
    if (!classes.has(name)) throw new Error(`${name} component not found`)
    const { generic, doc, params } = componentInfo(name)
    const sb = [`### ${name}${generic ? `<${generic}>` : ''}`, '']
    if (doc) sb.push(doc, '')
    // the same in every component
    const own = params.filter(x => !['class', 'UseGateway', 'AppMetadata'].includes(x.name) && !x.extra)
    if (!own.length) return [...sb, 'No parameters.'].join('\n')
    sb.push('```csharp')
    for (const p of own.sort((a, b) => b.required - a.required)) {
        const notes = [p.required && 'required', p.value && `default: ${p.value}`, p.doc].filter(Boolean).join('. ')
        sb.push(`${p.type} ${p.name}${notes ? `  // ${notes}` : ''}`)
    }
    sb.push('```')
    if (params.some(x => x.extra)) sb.push('', 'Other attributes are added to its HTML element.')
    return sb.join('\n')
}
const reference = names => names.map(componentReference).join('\n\n')

// --- guides ----------------------------------------------------------------

/** Examples are only useful to an agent when their parameters exist */
function checkExample(page, code) {
    for (const [, name, attrs] of code.matchAll(/<([A-Z]\w+)((?:\s+(?:[@\w:-]+)(?:=(?:"[^"]*"|'[^']*'|@\((?:[^()]|\([^()]*\))*\)|@?[^\s>]+))?)*)\s*\/?>/g)) {
        if (!componentNames.includes(name)) continue
        const names = [...componentInfo(name).params.map(x => x.name), ...componentInfo(name).generic.split(', ')]
        for (const [, attr] of attrs.replace(/=("[^"]*"|'[^']*'|@\((?:[^()]|\([^()]*\))*\))/g, '=""').matchAll(/\s([@\w:-]+)/g)) {
            const param = attr.replace(/^@bind-/, '').split(':')[0]
            if (/^[A-Z]/.test(param) && !names.includes(param)) problems.add(`${page}: <${name}> has no ${param} parameter`)
        }
    }
}

function toGuide(page) {
    const text = read(path.join(SITE, page + '.md'))
    const title = text.match(/^title:\s*(.+)$/m)[1].trim()
    let body = text.replace(/^---\n.*?\n---\n/s, '')
    for (const [, lang, code] of body.matchAll(/^```(\w*)\n(.*?)^```/gms)) if (['html', 'razor'].includes(lang)) checkExample(page, code)
    body = body
        .replace(/^<img [^>]*>\n/gm, '')
        .replace(/^<\/?[a-z]+(-[a-z]+)+( [^>]*)?>\n/gm, '') // Vue components in the website's docs
        .replace(/^```html$/gm, '```razor')
        .replace(/^:::\s*sh\s*\n(.*?)\n:::/gms, (_, s) => '```sh\n' + s.replace(/^`+|`+$/g, '') + '\n```')
        .replace(/\]\(\/(?!\/)/g, `](${URL}/`)
        .replace(new RegExp(`\\]\\(${URL}/blazor/([\\w-]+)(#[\\w-]+)?\\)`, 'g'), (m, x, hash) => PAGES[x] ? `](${x}.md${hash ?? ''})` : m)
        .replace(/\n{3,}/g, '\n\n').trim()
    return { title, body }
}

// --- output ----------------------------------------------------------------

const documented = new Set(Object.values(PAGES).flat())
const others = componentNames.filter(x => !documented.has(x) && !/^Heading/.test(x)).sort()
const write = (file, s) => fs.writeFileSync(path.join(OUT, file), s.trimEnd() + '\n')

fs.mkdirSync(OUT, { recursive: true })
if (!referenceOnly && !fs.existsSync(SITE)) throw new Error(`${SITE} not found, clone https://github.com/ServiceStack/docs.servicestack.net next to this repo`)

if (!referenceOnly)
    for (const file of fs.readdirSync(SITE))
        if (file.endsWith('.md') && !PAGES[file.slice(0, -3)]) problems.add(`${file} isn't included`)

const titles = {}
for (const [page, names] of Object.entries(PAGES)) {
    let guide
    if (referenceOnly) {
        guide = read(path.join(OUT, page + '.md')).split(MARKER)[0].trimEnd()
        titles[page] = guide.match(/^# (.+)$/m)[1]
    } else {
        const { title, body } = toGuide(page)
        titles[page] = title
        guide = `# ${title}\n\n${body}`
    }
    write(page + '.md', names.length ? `${guide}\n\n${MARKER}\n\n## API Reference\n\n${reference(names)}` : guide)
}
if (others.length) write('other-components.md', `# Other Components\n\n${reference(others)}`)
write('README.md', `# ServiceStack.Blazor

The docs for this version of the library. Each page has examples and an API Reference with every parameter, its type and default.

| Docs | Components |
|---|---|
${Object.entries(PAGES).map(([page, names]) => `| [${titles[page]}](${page}.md) | ${names.map(x => `\`${x}\``).join(', ')} |`).join('\n')}
${others.length ? `| [Other Components](other-components.md) | ${others.map(x => `\`${x}\``).join(', ')} |\n` : ''}
All components also have a \`class\` parameter for their CSS classes.

Screenshots of the examples are at [docs.servicestack.net/blazor/](${URL}/blazor/).
`)
for (const x of problems) console.warn('WARN ' + x)
console.log(`docs: ${fs.readdirSync(OUT).length} files, ${documented.size + others.length} components${problems.size ? `, ${problems.size} problems` : ''}`)
