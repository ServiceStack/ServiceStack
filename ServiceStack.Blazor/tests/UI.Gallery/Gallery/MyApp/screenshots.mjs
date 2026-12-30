// Captures the /examples used in https://docs.servicestack.net/blazor/ as .webp images
//
//   1. dotnet run
//   2. node screenshots.mjs <output folder> [Name ...]
//
// Needs Chrome, cwebp (brew install webp) and playwright-core, resolved from PLAYWRIGHT_DIR or this folder:
//   PLAYWRIGHT_DIR=~/.cache/check-page node screenshots.mjs ../../docs/wwwroot/img/pages/blazor/examples
import { execFileSync } from 'node:child_process'
import fs from 'node:fs'
import { createRequire } from 'node:module'
import path from 'node:path'

const [out, ...only] = process.argv.slice(2)
if (!out) { console.error('Usage: node screenshots.mjs <output folder> [Name ...]'); process.exit(2) }
const require = createRequire(path.resolve(process.env.PLAYWRIGHT_DIR ?? '.', 'package.json'))
const { chromium } = require('playwright-core')

const base = 'https://localhost:5001'
const click = text => page => page.getByRole('button', { name: text, exact: true }).first().click()
const dialog = page => page.locator('[role=dialog] button:visible').first().waitFor()

// name: { example, width, height, run, full: capture the page instead of cropping to the example, dark }
const shots = {
    'autoqueryschema': { example: 'AutoQuerySchemaBookings', width: 1280 },
    'autoqueryschema-dark': { example: 'AutoQuerySchemaBookings', width: 1280, dark: true },
    'autoqueryschema-new': { example: 'AutoQuerySchemaBookings', width: 1100, height: 760, full: true, query: '?new=1', run: dialog },
    'autoqueryschema-edit': { example: 'AutoQuerySchemaBookings', width: 1100, height: 760, full: true, query: '?edit=1', run: dialog },
    'autoqueryschema-columns': { example: 'AutoQuerySchemaColumns', width: 1000 },
    'autoqueryschema-custom': { example: 'AutoQuerySchemaCustom', width: 1100 },
    'autoquerygrid-readonly': { example: 'AutoQueryGridReadOnly', width: 1280 },
    'autoquerygrid-crud': { example: 'AutoQueryGridCrud', width: 1280 },
    'autoquerygrid-edit': { example: 'AutoQueryGridCrud', width: 1280, height: 900, full: true, query: '?edit=1', run: dialog },
    'autoquerygrid-columns': { example: 'AutoQueryGridColumns', width: 1100 },
    'autoquerygrid-columns-small': { example: 'AutoQueryGridColumns', width: 640 },
    'autoquerygrid-contacts': { example: 'AutoQueryGridContacts', width: 1400, height: 760, full: true },
    'autoquerygrid-contacts-edit': { example: 'AutoQueryGridContacts', width: 1400, height: 1100, full: true, query: '?edit=1', run: dialog },
    'datagrid': { example: 'DataGridDefault', width: 760 },
    'datagrid-styles': { example: 'DataGridStyles', width: 760 },
    'datagrid-columns': { example: 'DataGridColumns', width: 760 },
    'datagrid-selection': { example: 'DataGridSelection', width: 760, run: page => page.getByText('Lightning Crashes').click() },
    'autoform': { example: 'AutoFormBooking', width: 760 },
    'autoform-errors': { example: 'AutoFormBooking', width: 760, run: async page => {
        await page.locator('#Name').fill('First Booking!')
        await page.locator('#BookingStartDate').fill('2027-05-01T10:00')
        await page.locator('#example form button[type=submit]').click()
        await page.locator('[id$=-error]').first().waitFor()
    } },
    'autoform-defaults': { example: 'AutoFormDefaults', width: 760 },
    'schemaresults': { example: 'SchemaResultsExample', width: 900, run: async page => {
        await page.getByText('Booking 2').click()
        await page.getByText('Selected: Booking 2').waitFor()
    } },
    'schemainputs': { example: 'SchemaInputsExample', width: 640 },
    'jsonschemaform': { example: 'JsonSchemaForms', width: 760 },
    'jsonschemaform-errors': { example: 'JsonSchemaForms', width: 760, run: async page => {
        await page.locator('#example input[type=text]').first().fill('')
        await page.locator('#example input[type=text]').first().blur()
        await click('Save')(page)
    } },
    'autocreateform': { example: 'AutoCreateForms', width: 800 },
    'autocreateform-slideover': { example: 'AutoCreateFormSlideOver', width: 1100, height: 900, full: true, run: dialog },
    'autoeditform': { example: 'AutoEditForms', width: 800 },
    'autoformfields': { example: 'AutoFormFieldsForm', width: 800 },
    'customform': { example: 'CustomForm', width: 760, run: page => page.locator('#example input').first().fill('First Booking!') },
    'customform-errors': { example: 'CustomForm', width: 760, run: async page => {
        await click('Create Booking')(page)
        await page.locator('[id$=-error]').first().waitFor()
    } },
    'textinput': { example: 'TextInputs', width: 760 },
    'selectinput': { example: 'SelectInputs', width: 760 },
    'checkboxinput': { example: 'CheckboxInputs', width: 480 },
    'dynamicinput': { example: 'DynamicInputs', width: 760 },
    'fileinput': { example: 'FileInputs', width: 640 },
    'taginput': { example: 'TagInputs', width: 640 },
    'autocomplete': { example: 'Autocompletes', width: 640, height: 330, full: true, run: async page => {
        for (const name of ['Clara Beier', 'Jonas Bartell']) {
            await page.locator('#example input').nth(1).click()
            await page.getByText(name).last().click()
        }
        await page.locator('#example input').nth(0).click()
        await page.locator('#example li').first().waitFor()
    } },
    'lookupinput': { example: 'LookupInputs', width: 1100, height: 760, full: true, query: '?edit=1', run: dialog },
    'lookupinput-picker': { example: 'LookupInputs', width: 1100, height: 760, full: true, query: '?edit=1', run: async page => {
        await dialog(page)
        await page.locator('button[role=combobox], [role=dialog] button').filter({ hasText: 'Eula Breitenberg' }).click()
        await page.getByText('Select Contact').first().waitFor()
    } },
    'modaldialog': { example: 'ModalDialogs', width: 800, height: 420, full: true, run: click('Open Dialog') },
    'slideover': { example: 'SlideOvers', width: 900, height: 520, full: true, run: click('Open Panel') },
    'confirmdelete': { example: 'ConfirmDeletes', width: 360, run: page => page.locator('#example input[type=checkbox]').check() },
    'ensureaccess': { example: 'EnsureAccesses', width: 900, height: 420, full: true, user: null },
    'buttons': { example: 'Buttons', width: 560, run: click('Clicked 0 times') },
    'buttons-styles': { example: 'ButtonStyles', width: 760 },
    'links': { example: 'Links', width: 480 },
    'breadcrumbs': { example: 'BreadcrumbLinks', width: 480 },
    'tabs': { example: 'TabsExample', width: 640, run: page => page.getByRole('tab', { name: 'Room Service' }).click() },
    'navlist': { example: 'NavLists', width: 640 },
    'headings': { example: 'Headings', width: 480 },
    'darkmodetoggle': { example: 'DarkModeToggles', width: 200 },
    'darkmodetoggle-dark': { example: 'DarkModeToggles', width: 200, dark: true },
    'alert': { example: 'Alerts', width: 640 },
    'alert-html': { example: 'AlertHtml', width: 640 },
    'alertsuccess': { example: 'AlertSuccesses', width: 640 },
    'errorsummary': { example: 'ErrorSummaries', width: 640 },
    'loading': { example: 'Loadings', width: 420 },
    'previewformat': { example: 'PreviewFormats', width: 480 },
    'htmlformat': { example: 'HtmlFormatSingle', width: 480 },
    'htmlformat-list': { example: 'HtmlFormatList', width: 640 },
    'htmlformat-nested': { example: 'HtmlFormatNested', width: 1200 },
    'icon': { example: 'IconImages', width: 360 },
}

fs.mkdirSync(out, { recursive: true })
const browser = await chromium.launch({ channel: 'chrome' })
const names = only.length ? only : Object.keys(shots)
const queue = [...names]
let failed = 0

async function capture(name) {
    const { example, width, height = 700, run, full, dark, query = '', user = 'manager@email.com' } = shots[name]
    const context = await browser.newContext({
        viewport: { width, height }, deviceScaleFactor: 2, ignoreHTTPSErrors: true, colorScheme: dark ? 'dark' : 'light',
        reducedMotion: 'reduce', locale: 'en-US', timezoneId: 'America/New_York',
    })
    const problems = []
    try {
        if (user) {
            // Users seeded by Configure.Db.Migrations.cs
            const r = await context.request.post(`${base}/api/Authenticate`, { data: { provider: 'credentials', userName: user, password: 'p@55wOrd' } })
            if (!r.ok()) throw new Error(`Sign in failed: ${r.status()}`)
        }
        const page = await context.newPage()
        page.on('pageerror', e => problems.push(e.message))
        page.on('console', m => m.type() === 'error' && problems.push(m.text()))
        await page.goto(`${base}/examples/${example}${query}`, { waitUntil: 'networkidle' })
        await page.locator('#example').waitFor()
        await page.waitForTimeout(600) // interactive
        await run?.(page)
        await page.mouse.move(0, 0)
        await page.waitForTimeout(700) // transitions
        if (await page.locator('#blazor-error-ui').isVisible().catch(() => false)) problems.push('Blazor error')
        const png = path.join(out, `${name}.png`)
        if (full) await page.screenshot({ path: png })
        else await page.locator('#example').screenshot({ path: png })
        execFileSync('cwebp', ['-quiet', '-q', '85', png, '-o', path.join(out, `${name}.webp`)])
        fs.rmSync(png)
    } catch (e) {
        problems.push(e.message.split('\n')[0])
    }
    await context.close()
    if (problems.length) { failed++; console.log(`${name}: ${[...new Set(problems)].join(' | ').slice(0, 400)}`) }
}

await Promise.all(Array.from({ length: 4 }, async () => { while (queue.length) await capture(queue.shift()) }))
await browser.close()
console.log(`${names.length - failed} of ${names.length} captured without problems`)
process.exit(failed ? 1 : 0)
