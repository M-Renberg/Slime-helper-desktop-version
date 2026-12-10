# Arbetsregler & Bidragsguide för Slime Helper

För att hålla `main`-branchen stabil, dokumenterad och fri från trasig kod gäller följande arbetsflöde för **alla** ändringar (både egna och externa Pull Requests).

---

## 1. Obligatoriskt flöde

```text
skapa branch → koda & skriv tester → uppdatera docs → kör tester lokalt → pusha branch → öppna PR → grön CI → merge
```

1. **Skapa alltid en ny branch från `main`**
   - Använd tydliga namn: `feat/<kort-namn>`, `fix/<kort-namn>`, `docs/<kort-namn>` eller `chore/<kort-namn>`.
   - Commita eller force-pusha **aldrig** direkt till `main`.
2. **Koda & skriv/uppdatera tester**
   - Lägg till eller uppdatera enhetstester i `SlimeHelper/SlimeHelper.Tests/` för ny logik eller buggfixar.
   - Skriv alltid kodkommentarer på engelska och undvik onödiga namnbyten på befintliga klasser/metoder.
3. **Uppdatera dokumentationen (viktigt!)**
   - Varje ny funktion, inställning, kommando eller ändrat beteende **måste** dokumenteras i samma PR så att man alltid vet hur man använder och ställer in Slime:
     - `SlimeHelper/docs/SETUP_GUIDE.md` — installations- och användarguide (t.ex. TTS, STT, kalender, GitHub, Slack, genvägar).
     - `SlimeHelper/docs/ROADMAP.md` / `SlimeHelper/docs/COMPLETED_ROADMAP.md` — när roadmap-punkter påbörjas eller blir klara.
     - `SlimeHelper/README.md` / `README.md` — om övergripande funktioner eller snabbstart ändras.
4. **Verifiera lokalt innan push**
   - Bygg lösningen och kör alla enhetstester:
     ```powershell
     dotnet build SlimeHelper/SlimeHelper.slnx --configuration Release
     dotnet test SlimeHelper/SlimeHelper.Tests/SlimeHelper.Tests.csproj --configuration Release
     ```
5. **Pusha branchen och öppna en Pull Request mot `main`**
   - Beskriv kort *vad* som ändrats, *varför*, och *hur* det testats.
6. **Vänta på grön CI innan merge**
   - GitHub Actions-checken **`Build & Test`** (`.github/workflows/ci.yml`) måste vara grön innan PR:en mergeas in i `main`.

---

## 2. Säkerhet & hygien

- **Commita aldrig hemligheter:** `credentials.json`, API-nycklar, tokens och lokala `.user`-filer får aldrig checkas in (använd `credentials-exemple.json` som mall).
- **Lämna inte kvar temporära filer:** Undvik att commita `bin/`, `obj/`, `.vs/` eller backup-filer (`*.psd~`, `*.png~`).
- **Små, fokuserade PR:er:** Håll varje branch till en tydlig uppgift eller feature så att både code review och felsökning går snabbt.
