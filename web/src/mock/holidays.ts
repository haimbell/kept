import type { Holiday, HolidayCountry, Holidays } from '../api/holidays'
import { people } from './people'

/**
 * Public holidays (Admin → Public holidays) for Halden Group in 2026 and January 2027: most people in Malta, Dana in
 * Israel (Hebcal's list), support in the Philippines, one in Ukraine (listed, unticked: working days under martial
 * law), one in the US with Columbus Day and Veterans Day worked, and one whose time zone doesn't say. Two Philippine
 * days were added by hand.
 */
let n = 0
const day = (date: string, name: string, localName: string | null = null, off = true, manual = false): Holiday =>
  ({ id: `hol-${++n}`, date, name, localName, off, manual })

const lists: Record<string, Holiday[]> = {
  MT: [
    day('2026-01-01', "New Year's Day", 'L-Ewwel tas-Sena'), day('2026-02-10', "Feast of St Paul's Shipwreck", 'Il-Festa tan-Nawfraġju ta’ San Pawl'),
    day('2026-03-19', 'Feast of St Joseph', 'Il-Festa ta’ San Ġużepp'), day('2026-03-31', 'Freedom Day', 'Jum il-Ħelsien'),
    day('2026-04-03', 'Good Friday', 'Il-Ġimgħa l-Kbira'), day('2026-05-01', "Workers' Day", 'Jum il-Ħaddiem'),
    day('2026-06-07', 'Sette Giugno', 'Sette Giugno'), day('2026-06-29', 'Feast of St Peter and St Paul', 'L-Imnarja'),
    day('2026-08-15', 'Assumption Day', 'Santa Marija'), day('2026-09-08', 'Victory Day', 'Il-Vittorja'),
    day('2026-09-21', 'Independence Day', 'Jum l-Indipendenza'), day('2026-12-08', 'Immaculate Conception', 'Il-Kunċizzjoni'),
    day('2026-12-13', 'Republic Day', 'Jum ir-Repubblika'), day('2026-12-25', 'Christmas Day', 'Il-Milied'),
    day('2027-01-01', "New Year's Day", 'L-Ewwel tas-Sena'),
  ],
  IL: [
    day('2026-04-01', 'Erev Pesach', 'ערב פסח', false), day('2026-04-02', 'Pesach I', 'פסח א׳'), day('2026-04-08', 'Pesach VII', 'פסח ז׳'),
    day('2026-04-22', 'Yom HaAtzma’ut', 'יום העצמאות'), day('2026-05-21', 'Erev Shavuot', 'ערב שבועות', false), day('2026-05-22', 'Shavuot', 'שבועות'),
    day('2026-09-11', 'Erev Rosh Hashana', 'ערב ראש השנה', false), day('2026-09-12', 'Rosh Hashana', 'ראש השנה'),
    day('2026-09-13', 'Rosh Hashana II', 'ראש השנה ב׳'), day('2026-09-20', 'Erev Yom Kippur', 'ערב יום כיפור', false),
    day('2026-09-21', 'Yom Kippur', 'יום כיפור'), day('2026-09-25', 'Erev Sukkot', 'ערב סוכות', false), day('2026-09-26', 'Sukkot I', 'סוכות א׳'),
    day('2026-10-03', 'Shmini Atzeret', 'שמיני עצרת'),
  ],
  PH: [
    day('2026-01-01', "New Year's Day", 'Bagong Taon'), day('2026-04-02', 'Maundy Thursday', 'Huwebes Santo'),
    day('2026-04-03', 'Good Friday', 'Biyernes Santo'), day('2026-04-09', 'Day of Valor', 'Araw ng Kagitingan'),
    day('2026-05-01', 'Labour Day', 'Araw ng Paggawa'), day('2026-06-12', 'Independence Day', 'Araw ng Kalayaan'),
    day('2026-08-31', 'National Heroes Day', 'Araw ng mga Bayani'), day('2026-11-30', 'Bonifacio Day', 'Araw ni Bonifacio'),
    day('2026-12-24', 'Christmas Eve', null, true, true), day('2026-12-25', 'Christmas Day', 'Araw ng Pasko'),
    day('2026-12-30', 'Rizal Day', 'Araw ni Rizal'), day('2026-12-31', 'Last day of the year', null, true, true),
    day('2027-01-01', "New Year's Day", 'Bagong Taon'),
  ],
  UA: [
    day('2026-01-01', "New Year's Day", 'Новий рік', false), day('2026-03-08', "International Women's Day", 'Міжнародний жіночий день', false),
    day('2026-04-12', 'Easter Sunday', 'Великдень', false), day('2026-05-01', 'Labour Day', 'День праці', false),
    day('2026-05-08', 'Day of Remembrance and Victory', 'День пам’яті та перемоги', false), day('2026-05-31', 'Trinity Sunday', 'Трійця', false),
    day('2026-06-28', 'Constitution Day', 'День Конституції', false), day('2026-07-15', 'Statehood Day', 'День Української Державності', false),
    day('2026-08-24', 'Independence Day', 'День Незалежності', false), day('2026-10-01', 'Defenders Day', 'День захисників і захисниць', false),
    day('2026-12-25', 'Christmas Day', 'Різдво Христове', false), day('2027-01-01', "New Year's Day", 'Новий рік', false),
  ],
  US: [
    day('2026-01-01', "New Year's Day"), day('2026-01-19', 'Martin Luther King, Jr. Day'), day('2026-02-16', "Presidents' Day"),
    day('2026-05-25', 'Memorial Day'), day('2026-06-19', 'Juneteenth'), day('2026-07-03', 'Independence Day'),
    day('2026-09-07', 'Labor Day'), day('2026-10-12', 'Columbus Day', null, false), day('2026-11-11', 'Veterans Day', null, false),
    day('2026-11-26', 'Thanksgiving Day'), day('2026-12-25', 'Christmas Day'), day('2027-01-01', "New Year's Day"),
    day('2027-01-18', 'Martin Luther King, Jr. Day'),
  ],
}

export const countries = Object.keys(lists).map((code) => ({ code, name: code }))

/** A year by country, or without one the next 60 days from MOCK_NOW (1 December 2026 to 29 January 2027). */
export function holidays(year: number | null): Holidays {
  const [from, to] = year ? [`${year}-01-01`, `${year}-12-31`] : ['2026-12-01', '2027-01-29']
  const placed = people.map((p) => ({ p: { id: p.id, name: p.name }, c: p.countryInUse ?? null }))
  const list: HolidayCountry[] = Object.entries(lists).map(([code, days]) => ({
    code, name: code, covered: true, source: code === 'IL' ? 'hebcal.com' : 'date.nager.at',
    people: placed.filter((x) => x.c === code).map((x) => x.p),
    holidays: days.filter((d) => d.date >= from && d.date <= to),
  })).filter((c) => c.people.length).sort((a, b) => b.people.length - a.people.length)
  return { year, from, to, countries: list, unplaced: placed.filter((x) => !x.c).map((x) => x.p), available: countries, fetchFailed: false }
}

export function setOff(id: string, off: boolean): Holiday | undefined {
  const h = Object.values(lists).flat().find((x) => x.id === id)
  if (h) h.off = off
  return h
}
