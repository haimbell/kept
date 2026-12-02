const names: Record<string, string> = {
  gmail: 'Gmail', 'gmail-shared': 'Gmail', slack: 'Slack', github: 'GitHub', jira: 'Jira', confluence: 'Confluence', twenty: 'Twenty',
  'google-calendar': 'Google Calendar', webhook: 'Webhook', fireflies: 'Fireflies',
}

/** A source's provider as people know it (gmail → Gmail); unknown ones as they are. */
export const providerName = (provider: string) => names[provider] ?? provider
