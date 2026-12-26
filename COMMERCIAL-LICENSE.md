# ESPB Desktop Client — Commercial License

`ESPB_Desktop_Client` and the `Espb.ControlClient` library are dual-licensed:

1. **Open Source — GNU Affero General Public License v3.0 (GNU AGPLv3)** — see [`LICENSE`](LICENSE).
2. **Commercial License** — governed by the terms summarized below and executed per customer/product agreement.

---

## Why Dual Licensing?

Under **GNU AGPLv3**, if you embed `Espb.ControlClient`, modify `ESPB_Desktop_Client`, or offer a modified translation/management service over a network, you must make the corresponding source code of your application available under AGPLv3 (including Section 13 network-interaction terms).

A **Commercial License** relieves you from AGPLv3 copyleft and source-disclosure obligations so you can:

* Embed `Espb.ControlClient` inside proprietary / closed-source Windows, Linux, or macOS applications and internal enterprise tools.
* Distribute customized or OEM-branded desktop/CLI utilities built on `ESPB_Desktop_Client` or `Espb.ControlClient` under your own proprietary EULA.
* Ship commercial device management software paired with ESP32 hardware products without open-sourcing your proprietary firmware, UI, or cloud backend.

---

## License-Only Model (No Support Included)

ESPB is maintained independently. To keep licensing accessible and predictable:

* **License-Only by default**: A Commercial License grants usage, embedding, and proprietary distribution rights **AS IS**, with **no support obligations, custom development, or SLA** included.
* **Optional consulting**: Dedicated engineering, custom protocol extensions, or priority bugfixes are only provided if separately agreed in writing.

---

## Typical Commercial Tiers

| Tier | Intended Scope |
| --- | --- |
| **Indie / Single Product** | One commercial product line or internal business application (binary redistribution without source disclosure). |
| **Business / Multi-Product** | Multiple products, teams, or white-label OEM device management distributions within one company. |
| **Enterprise / Platform** | Organization-wide use, SaaS/network-service integration, and custom enterprise terms. |

*(Pair this with an ESPB Firmware/Platform Commercial License when shipping proprietary ESP32 firmware running `components/espb`, `components/espb_manager`, or `projects/llvm_espb` — see the main `ESPB` repository's `COMMERCIAL-LICENSE.md`.)*

---

## Third-Party Components

Commercial licensing covers original `ESPB_Desktop_Client` and `Espb.ControlClient` code authored by Smersh. Third-party runtime packages (such as .NET / `System.Text.Json`) remain subject to their respective open-source licenses (e.g., MIT).

---

## Obtain a Commercial License

* **Email**: `smersh@bk.ru` (include company/individual name, product description, and target tier)
* **Project / Boosty**: https://boosty.to/espb
* **Web Translator**: http://espb.runasp.net/

Copyright (c) 2025-2026 Smersh. All rights reserved for commercial licensing.
