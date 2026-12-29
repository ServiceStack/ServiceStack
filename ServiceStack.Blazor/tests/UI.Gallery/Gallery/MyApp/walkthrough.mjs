// Captures the steps of the <AutoQuerySchema> walkthrough in https://docs.servicestack.net/blazor/
// Run this App then: PLAYWRIGHT_DIR=~/.cache/check-page node walkthrough.mjs <out folder>
// Writes step1.webp.. and steps.json with each step's URL and where it clicks next
import fs from 'node:fs'
import path from 'node:path'
import { createRequire } from 'node:module'
import { execFileSync } from 'node:child_process'

const require = createRequire(path.join(process.env.PLAYWRIGHT_DIR ?? process.cwd(), 'package.json'))
const { chromium } = require('playwright-core')
const base = process.env.BASE_URL ?? 'https://localhost:5001'
const out = process.argv[2]
if (!out) { console.error('Usage: node walkthrough.mjs <out folder>'); process.exit(1) }
fs.mkdirSync(out, { recursive: true })

const width = 1200, height = 800
const browser = await chromium.launch({ channel: 'chrome' })
const context = await browser.newContext({
    viewport: { width, height }, deviceScaleFactor: 2, ignoreHTTPSErrors: true, colorScheme: 'light',
    reducedMotion: 'reduce', locale: 'en-US', timezoneId: 'America/New_York',
})
const api = async (method, name, data) => {
    const r = await context.request.fetch(`${base}/api/${name}`, { method, data })
    if (!r.ok()) throw new Error(`${name} failed: ${r.status()} ${await r.text()}`)
    return r.status() === 204 ? null : r.json()
}
await api('POST', 'Authenticate', { provider: 'credentials', userName: 'manager@email.com', password: 'p@55wOrd' })

const day = n => new Date(Date.now() + n * 864e5).toISOString().slice(0, 10) + 'T15:00:00Z'
const guests = [
    ['Ava Thompson', 'Suite', 21, 320, 3, 7, 'BOOK10'], ['Noah Williams', 'Double', 14, 180, 5, 9], ['Mia Rossi', 'Queen', 17, 210, 8, 11, 'BOOK25'],
    ['Lucas Meyer', 'Single', 4, 95, 9, 12], ['Isla Campbell', 'Suite', 22, 340, 12, 19], ['Kenji Tanaka', 'Twin', 9, 150, 14, 16],
    ['Sofia Alvarez', 'Queen', 18, 225, 16, 21, 'BOOK10'], ['Oliver Brown', 'Suite', 23, 360, 20, 24],
]
const renamed = { 1: 'Grace Kim', 2: 'Ethan Clarke', 3: 'Chloe Martin' }, original = {}
const ids = [], steps = [], problems = []
try {
    for (const [id, name] of Object.entries(renamed)) {
        original[id] = (await api('GET', `QueryBookings?Id=${id}`)).results[0].name
        await api('PATCH', 'UpdateBooking', { id: +id, name })
    }
    for (const [name, roomType, roomNumber, cost, from, to, couponId] of guests) {
        ids.push((await api('POST', 'CreateBooking', { name, roomType, roomNumber, cost, bookingStartDate: day(from), bookingEndDate: day(to), couponId })).id | 0)
    }
    const page = await context.newPage()
    page.on('pageerror', e => problems.push(e.message))
    page.on('console', m => m.type() === 'error' && problems.push(m.text()))
    await page.goto(`${base}/examples/AutoQuerySchemaBookings`, { waitUntil: 'networkidle' })
    await page.waitForTimeout(800)

    async function step(next) {
        await page.mouse.move(0, height - 1)
        await page.waitForTimeout(700)
        const n = steps.length + 1, png = path.join(out, `step${n}.png`)
        const url = new URL(page.url())
        const box = next && await next.boundingBox()
        steps.push({ url: '/bookings' + url.search, click: box && [(box.x + box.width / 2) / width * 100, (box.y + box.height / 2) / height * 100].map(x => +x.toFixed(1)) })
        await page.screenshot({ path: png })
        execFileSync('cwebp', ['-quiet', '-q', '85', png, '-o', path.join(out, `step${n}.webp`)])
        fs.rmSync(png)
        await next?.click()
    }
    await walk(page, step)
} finally {
    for (const id of ids) await api('DELETE', 'DeleteBooking', { id }).catch(e => problems.push(e.message))
    for (const id in original) await api('PATCH', 'UpdateBooking', { id: +id, name: original[id] }).catch(e => problems.push(e.message))
    await browser.close()
}
fs.writeFileSync(path.join(out, 'steps.json'), JSON.stringify(steps, null, 2))
console.log(steps, problems)
process.exit(problems.length ? 1 : 0)

async function walk(page, step) {
    const button = name => page.getByRole('button', { name, exact: true })
    const dialog = page.getByRole('dialog')
    const sleep = ms => page.waitForTimeout(ms)

    // 1. Query
    await step(page.locator('thead td, thead th').filter({ hasText: 'Room Type' }).first())
    // 2. Filter
    await sleep(500)
    await page.locator('#Suite').check()
    await step(button('Save'))
    // 3. Filtered
    await sleep(800)
    await step(button('Create Booking'))
    // 4. Create
    await sleep(800)
    await dialog.locator('#Name').fill('Emma Wilson')
    await dialog.locator('#RoomType').selectOption('Suite')
    await dialog.locator('#RoomNumber').fill('24')
    await dialog.locator('#BookingStartDate').fill(day(28).slice(0, 16))
    await dialog.locator('#BookingEndDate').fill(day(33).slice(0, 16))
    await dialog.locator('button#CouponId').scrollIntoViewIfNeeded()
    await step(dialog.locator('button#CouponId'))
    // 5. Look up
    await sleep(1000)
    await step(page.locator('tbody tr').filter({ hasText: 'BOOK25' }).last())
    // 6. Validate
    await sleep(800)
    await dialog.getByRole('button', { name: 'Create Booking' }).click()
    await sleep(800)
    await step(dialog.locator('#Cost'))
    await dialog.locator('#Cost').fill('380')
    await dialog.getByRole('button', { name: 'Create Booking' }).click()
    // 7. Save
    await sleep(1200)
    const last = (await api('GET', 'QueryBookings?OrderByDesc=Id&Take=1')).results[0]
    if (last.name === 'Emma Wilson') ids.push(last.id)
    await step()
}
