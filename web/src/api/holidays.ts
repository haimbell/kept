import { request } from './http'

/**
 * Public holidays per country (Admin → Public holidays, issue #162). Everyone gets their country's days off in Kept,
 * so nobody adds them to their own calendar; the admin unticks the days the company works and adds the ones the
 * list doesn't have.
 */
export interface Holiday {
  id: string
  /** yyyy-MM-dd */
  date: string
  name: string
  /** The name in the country's language, when it differs. */
  localName: string | null
  off: boolean
  /** Added by an admin: can be removed. A fetched day is unticked instead. */
  manual: boolean
}

export interface HolidayPerson {
  id: string
  name: string
}

export interface HolidayCountry {
  code: string
  name: string
  people: HolidayPerson[]
  holidays: Holiday[]
  /** The public list covers this country; false: only days added by hand. */
  covered: boolean
  /** Where its list comes from: "date.nager.at", or "hebcal.com" for Israel. */
  source: string
}

export interface Holidays {
  /** The year shown by country; null: the next 60 days (from–to), by date. */
  year: number | null
  /** yyyy-MM-dd, inclusive. */
  from: string
  to: string
  countries: HolidayCountry[]
  /** People whose country Kept can't tell from their time zone. */
  unplaced: HolidayPerson[]
  /** Countries the public list covers, for the country picker. */
  available: { code: string; name: string }[]
  fetchFailed: boolean
}

export const holidaysApi = {
  countries: () => request<{ code: string; name: string }[]>('GET', '/api/admin/holidays/countries'),
  get: (year?: number) => request<Holidays>('GET', `/api/admin/holidays${year ? `?year=${year}` : ''}`),
  setOff: (id: string, off: boolean) => request<Holiday>('PUT', `/api/admin/holidays/${id}`, { off }),
  add: (body: { country: string; date: string; name: string }) => request<Holiday>('POST', '/api/admin/holidays', body),
  remove: (id: string) => request<void>('DELETE', `/api/admin/holidays/${id}`),
  /** null: back to the country of their time zone. */
  setCountry: (personId: string, country: string | null) =>
    request<{ country: string | null; countryInUse: string | null }>('PUT', `/api/people/${personId}/country`, { country }),
}

/** The country's flag from its code (regional indicator letters). */
export const flag = (code: string) => String.fromCodePoint(...[...code.toUpperCase()].map((c) => 0x1f1e6 + c.charCodeAt(0) - 65))

/** The country's name in the UI language ("Malta", "מלטה"); the code when the browser doesn't know it. */
export function countryName(code: string, locale: string): string {
  try {
    return new Intl.DisplayNames([locale], { type: 'region' }).of(code) ?? code
  } catch {
    return code
  }
}
