# Distribution compliance

State on 2026-12-31 (`PX-516`). This is a technical reading of license texts and US-centred sources by the project. It is **not legal advice**.

**Public release is blocked.** Nothing in this document authorizes a publication or a package.

## Distribution model

- Parallax Studio is free, noncommercial, open-source software by an individual developer, developed with AI assistance, under the Apache License 2.0.
- It does not include, download, install, copy or delete libmpv, MakeMKV, libaacs, libbdplus or libdvdcss. Users obtain and manage them independently.
- It detects and uses such software when the user has installed it.

## Disposition

- **Conditionally clear:** no unmet requirement was found, as long as the condition holds.
- **Open:** a question that this project cannot answer itself. It is not an established violation.
- **Unmet:** a requirement that applies and is not fulfilled.

| Item | Source code | Portable package | Installer | Condition or open question |
| --- | --- | --- | --- | --- |
| **L01** GPL and libmpv | Conditionally clear | Conditionally clear | Conditionally clear | Never bundle, mirror or download libmpv. Whether an application written to load a GPL library has obligations when it ships without it has not been settled by a court as far as we know |
| **L02** Copy protection | Open | Open | Open | See below |
| **L03** Codec patents | Conditionally clear | Conditionally clear | Conditionally clear | Ship no codec |
| **L04** TMDB, commercial use | Conditionally clear | Conditionally clear | Conditionally clear | No fee, advertising, sponsorship or donations without asking TMDB first. Keep attribution, the 180-day limit and the deletion |
| **L05** TMDB, "descrambling equipment" | Open | Open | Open | See below |
| **L06** Microsoft redistribution terms | Not applicable | **Unmet** by the self-contained package | **Unmet** by the self-contained package | Not applicable to a package without the files named below |

### L01: GPL

The accepted libmpv is a build under GPL version 3 or later. The GPL permits running it and combining it privately without conditions ([section 2](https://www.gnu.org/licenses/gpl-3.0.html)). mpv publishes its client header under the [ISC license](https://raw.githubusercontent.com/mpv-player/mpv/v0.42.0/include/mpv/client.h) so that wrappers outside mpv can use it. In the strictest reading, that of the Free Software Foundation, a combination is under the GPL as a whole while its modules [may have compatible licenses](https://www.gnu.org/licenses/gpl-faq.html#IfLibraryIsGPL). The Apache License 2.0 is [compatible with GPL version 3](https://www.apache.org/licenses/GPL-compatibility.html). Packages up to `1.0-dev.5.12` contain a libmpv. They are private and must stay so.

### L02: copy protection (open)

[17 U.S.C. § 1201](https://www.copyright.gov/title17/92chap12.html) forbids offering or providing technology that is primarily designed for circumvention, has little other use, or is marketed for it. The text has no general exception for free or noncommercial software. Its criminal provision (§ 1204) requires commercial advantage or private financial gain. The [regulatory exemptions](https://www.ecfr.gov/current/title-37/chapter-II/subchapter-A/part-201/section-201.40) concern acts of users, not tools.

What `PX-516` changed: the repository no longer downloads libaacs, libbdplus or libdvdcss and no longer copies LibMMBD.

What stays open, for qualified legal advice before binaries are published:

1. naming an engine build that contains libdvdcss, with its checksum and without a download link;
2. telling libbluray where a LibMMBD is that the user installed, and the link to the MakeMKV website;
3. earlier public commits, which still contain the bootstrap. History is not rewritten.

### L05: TMDB (open)

TMDB's [API terms](https://www.themoviedb.org/api-terms-of-use) exclude applications that "in TMDB's sole discretion" are used in connection with "descrambling equipment". Only TMDB can say whether that covers a player that can use a separately installed component for protected discs. The likely consequence would be the loss of API access. Online posters are optional, and each user supplies a token of their own.

### L06: Microsoft redistribution terms

Microsoft [lists the files](https://github.com/dotnet/core/blob/main/license-information-windows.md) of .NET on Windows that are not under the MIT license. The self-contained packages contain six of them:

| Files | License text that applies |
| --- | --- |
| `coreclr.dll`, `Microsoft.DiaSymReader.Native.amd64.dll`, `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll`, `wpfgfx_cor3.dll` | [Microsoft .NET Library License](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm) |
| `D3DCompiler_47_cor3.dll` | [Microsoft Windows SDK License](https://learn.microsoft.com/en-us/legal/windows-sdk/license), `EULAID:WIN10SDK.RTM.AUG_2018_en-US`, with its [redistribution list](https://learn.microsoft.com/en-us/legal/windows-sdk/redist) |

Both apply to free software as well. Showing the licenses, or asking for their acceptance, is **not sufficient by itself**. A distributor must also:

- have distributors and end users agree to terms that protect the files at least as much as the Microsoft terms do;
- indemnify, defend and hold Microsoft harmless from claims related to the distribution or use of the application, within the limits stated in each license. This binds the publisher personally;
- distribute the files only as part of the application, which must add significant primary functionality of its own, and unmodified;
- show a valid copyright notice of the application;
- not use Microsoft's trademarks in the application's name or suggest an endorsement;
- not place the files under a license that requires disclosing their source or permits modifying them. The Apache License of this project must therefore visibly exclude them.

Microsoft has published [no guidance](https://learn.microsoft.com/en-us/answers/a/13087493) on how a ZIP that anyone can download obtains such an agreement.

## Proposed packages

Approved by CD as the direction, **not implemented**. Changing the packages needs separate authorization.

**Installer and portable ZIP, both framework-dependent.** They contain Parallax Studio, the WebView2 SDK files and their notices, and no .NET runtime. None of the six files above is then distributed, so `L06` does not apply. This is the smallest change that removes the requirement instead of having to fulfil it.

| Consequence | Handling |
| --- | --- |
| Users need the .NET 10 Desktop Runtime (x64) | State it in the README, the release notes and on the download page. The .NET host shows its own message with a link when the runtime is missing |
| The runtime must stay user-managed | Setup may check for it and explain. It must not bundle, download or install it |
| The launcher `.exe` files still come from .NET | They are not on Microsoft's list of exceptions and are under the MIT license. Keep the MIT notice |
| WebView2 SDK files remain | Keep `licenses/webview2` |
| The gate and its tests expect a runtime | Change the policy, allowlist, required files and tests, and make the six files prohibited names |
| Security updates | Come from Microsoft for the installed runtime, not from Parallax Studio |

To verify when it is authorized: the exact file list of a framework-dependent publish against Microsoft's list, the start without a runtime, and an upgrade from a self-contained version, which must remove the old runtime files.

A self-contained package remains possible only if every condition in `L06` is met and the owner accepts the indemnity.

## Before anything is published

**Source code**

1. Independent review and integration of `PX-516`.
2. A decision on the public GitHub repository, which still shows `1.0-dev.5.5.6` with the old bootstrap.
3. Owner decision on the name in public metadata. This is a privacy question, not a license requirement.

**Installer and portable package, in addition**

4. Authorization, implementation and qualification of the framework-dependent packages (`L06`).
5. Qualified legal advice on `L02`, or a documented owner decision to accept the remaining risk.
6. An answer from TMDB on `L05`, or a documented owner decision.
7. Signing. No license examined requires it. Unsigned files cause Windows warnings, and the Typezer∅ release standard asks for a detached signature. Parallax Studio has no signing key or certificate yet.
