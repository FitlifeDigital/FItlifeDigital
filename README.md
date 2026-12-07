# FitLife Digital — Frontend (Blazor .NET 9)

Brugergrænseflade i C# / Blazor Web App (.NET 9) for både **Medlemsappen (mobil)** og **Trænerportalen (web)** – inkl. **Split-Screen Demo Mode** til live-demonstration af genstartsprocessen på tværs af microservices.

## Designsystem (Style Tile)
- **Farver (60 / 30 / 10):** Kridt (`#FAF8F5`), Espresso (`#2A1F18`) og Puls-orange (`#FF5500`)
- **Typografi:** `Anton` (display og nøgletal) + `Inter` (brødtekst og knapper)
- **Ikoner:** Lucide

## Kør lokalt

```bash
dotnet run --project FitLifeDigital.Web
```

Åbn derefter `http://localhost:5100`:
- `/` – **Split-Screen Live Demo** (Medlemsapp til venstre + Trænerportal til højre)
- `/trainer` – **Trænerportal** (Sara Holm)
- `/member` – **Medlemsapp** (Theis Nørgaard)
- `/login` – **JWT-login** mod `IdentityService` (`POST /auth/login`)
- `/health` – Container health check
