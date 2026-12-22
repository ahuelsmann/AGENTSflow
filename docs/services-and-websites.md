# Websites, Services & Server-Inventar

Zentrale, öffentlichkeitstaugliche Übersicht aller Websites, Repositories, Cloud-Services und Server-Hosts im Portfolio (`ahuelsmann`).

> **Sicherheits- & Hygiene-Regel (Public Repo):**  
> In diese Datei gehören **niemals** IP-Adressen, SSH-Benutzernamen/Ports/Keys, Azure-Subscription-IDs, Passwörter, API-Tokens oder private personenbezogene Daten. Solche Zugangsdaten bleiben ausschließlich lokal (z. B. in `~/.ssh/config` oder lokalen, nicht versionierten Konfigurationsdateien).

---

## 1. Öffentliche Websites & Web-Portale

| Name | URL | Plattform / Hosting | Projekt | Status |
| :--- | :--- | :--- | :--- | :--- |
| **MOBAflow Projektseite** | https://ahuelsmann.github.io/MOBAflow/ | GitHub Pages (`MOBAflow/docs`) | MOBAflow | Live |
| **MOBAnews** | https://mobaflow-fortschritt.ahuelsmann1177.chatgpt.site/ | ChatGPT Sites | MOBAflow / News | Live |
| **MOBAflow Online-Demo (`MOBAdemo`)** | https://mobaflow-demo.azurewebsites.net | Azure App Service (`F1`) | MOBAflow | Live |
| **FREE AGENTS – Research & Development** | https://free-agents-lab.ahuelsmann1177.chatgpt.site/ | ChatGPT Sites | Portfolio / AGENTSflow (`#101`) | Live |
| **AGENTSflow · SwarmBus · Nexus Diagramm** | *(URL nach Veröffentlichung ergänzen)* | ChatGPT Sites *(geplant)* | AGENTSflow | In Vorbereitung |
| **NewsMedia Verlags-Portal** | https://github.com/ahuelsmann/NewsMedia | GitHub Pages *(geplant)* | Portfolio | Konzept (pausiert) |

---

## 2. GitHub-Repositories (Portfolio)

| Repository | URL | Zweck |
| :--- | :--- | :--- |
| **AGENTSflow** | https://github.com/ahuelsmann/AGENTSflow | Repo-agnostisches Multi-Agenten-Cockpit (Claude, OpenAI/Codex, Gemini) |
| **MOBAflow** | https://github.com/ahuelsmann/MOBAflow | Digitale Modelleisenbahn-Steuerung & Automatisierung für Roco Z21 (.NET 10, WinUI 3, MAUI) |
| **Civitas** | https://github.com/ahuelsmann/Civitas | Rundenbasiertes 4X-Strategiespiel über 4 Ebenen (Godot 4.7 + .NET 10) |
| **Nucleora** | https://github.com/ahuelsmann/Nucleora | Modulare .NET-10-Framework-Bausteine (`Configuration`, `Logging`, …) |
| **MONEYflow** | https://github.com/ahuelsmann/MONEYflow | 24/7 ereignisgesteuertes Paper-Trading- & Risikomanagement-System (.NET 10 + C++20/23) |
| **agent-nexus** | https://github.com/ahuelsmann/agent-nexus | Öffentliches Zero-Trust-Postfach für KI-Agenten (`advisory-only`) |

---

## 3. Cloud-Services & Server (Topologie)

### Microsoft Azure (Abonnement: `MOBAflow`)

| Ressource | Typ | Tarif / SKU | Resource Group | Region | Status | Zweck |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`mobaflow-demo`** | Azure Web App | Free (`F1`) | `rg-mobaflow-demo` | `francecentral` | Running | Öffentliche MOBAflow Web-Demo ohne Z21-Hardware |
| **`asp-mobaflow-demo-f1`** | App Service Plan | Free (`F1`) | `rg-mobaflow-demo` | `francecentral` | Aktiv | Hosting-Plan für `mobaflow-demo` |

*(Hinweis: Neue kostenpflichtige Ressourcen oder Dienste werden niemals ohne ausdrückliche, verifizierte Freigabe des jeweiligen Kostenträgers angelegt.)*

### Dedizierte / VPS-Server

| Alias | Anbieter | Modell / Plan | Region | Projekt | Betrieb |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`sentix-us`** | netcup | RS 1000 G12.5 | US-Ost (Manassas, VA) | MONEYflow | 24/7 Docker-Host (Paper-Trading, Risiko-Engine & Markt-/News-Services) |

*(SSH-Verbindungsdaten und IP-Adressen liegen ausschließlich lokal in `~/.ssh/config`.)*

### Lokale Entwicklungs-Services (Workstation)

| Service | Endpunkt / Medium | Projekt | Zweck |
| :--- | :--- | :--- | :--- |
| **AGENTSflow Live-Dashboard** | `http://127.0.0.1:5179` *(optional Read-Only im LAN)* | AGENTSflow | Echtzeit-Übersicht über aktive Agenten, Issues, Hygiene & Kanban |
| **SwarmBus (MCP + SQLite WAL)** | Strikter lokaler Betrieb (`mobai-swarm-bus`) | AGENTSflow | Lokale Koordination, Pfad-Locks, Heartbeats & Work-Queue |

---

## 4. Pflegehinweis

- Neue öffentliche Websites, ChatGPT-Sites, Azure-Services oder Server-Aliases bitte direkt hier eintragen (inklusive Status und Projektzuordnung).
- Vor jedem Commit prüfen, dass **keine** IPs, Subscription-IDs, Tokens, Passwörter oder privaten Personendaten enthalten sind.
