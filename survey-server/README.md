# PC Checkup survey server

A small Cloudflare Worker that receives finished surveys from the personal edition and stores them in a
Cloudflare D1 database. The free plan is enough.

**Stored:** the three choices, the app version, and the day. **Never stored:** IP addresses, exact times, or any
ID for the person or computer. Cloudflare sees the IP address of each request, as any web host does, and uses it
briefly to limit abuse.

It refuses "Under 18" answers, anything that isn't one of the survey's choices, and more than about 10 tries a
minute from one address. There's no web page or address for reading answers. Only your Cloudflare account can.

Nothing proves that an answer came from a real copy of the app, so someone determined could send made-up ones.
Treat the results as a guide.

## Set up (once)

**Already done.** The live address is `https://pccheckup-survey.vinceworks.workers.dev/survey`.
These steps are for setting it up again on another account.

Run these in this folder. You need a free [Cloudflare account](https://dash.cloudflare.com/sign-up) and Node.js.

```powershell
npm install
npx wrangler login
npx wrangler d1 create pccheckup-survey      # Copy the database_id it prints into wrangler.toml
npx wrangler d1 migrations apply pccheckup-survey --remote
npm run deploy                               # Prints the address, ending in .workers.dev
```

Then set `Survey.Endpoint` in `src/Core/Survey.cs` to that address plus `/survey`, and build. To check it, send an
example answer and then remove it:

```powershell
..\build\PCCheckup.Tests-Personal.exe --test-survey-send https://pccheckup-survey.<your-name>.workers.dev/survey
npx wrangler d1 execute pccheckup-survey --remote --command "DELETE FROM answers WHERE app_version = '0.0'"
```

The address is built into every installed copy, so don't rename the Worker or your workers.dev name later.

## See the results

```powershell
npm run results
```

Or open the database in the Cloudflare dashboard.

## Changing the survey

The choices are in `src/Core/Survey.cs` (the app) and `src/choices.json` here, and an app test checks that they
match. Deploy the server before releasing an app with new choices.

Run `npm test` to test the server.
