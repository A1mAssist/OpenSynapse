# Privacy policy

Last updated: December 6, 2026.

OpenSynapse is maintained by [A1mAssist](https://github.com/A1mAssist). It manages hardware and settings on your Windows computer. It has no OpenSynapse account system, advertising, usage analytics, or profile cloud sync. It does not automatically send crash reports or diagnostic bundles to the maintainers. Some features contact external services as described below.

## Data processed on your computer

| Data | Purpose and handling |
|---|---|
| Device information | Read identifiers, firmware, serial numbers, battery levels, and supported settings to discover and control your hardware. Relevant values can appear in local diagnostics. |
| Profiles and macros | Store device settings, mappings, macro steps, application rules, and your preferences locally. Macro recordings contain the input you record. |
| Application and input state | Detect foreground/running executable paths for application rules, and process input for shortcuts, mappings, and macros. Configured paths and related errors can appear in local settings or logs. |
| Screen and audio samples | Screen-based lighting samples the display; audio-reactive lighting samples playback audio. The effect pipeline processes these locally and sends the resulting lighting values to the devices you select, which can include a paired Hue bridge. It does not upload the captured screen images or audio to the maintainers. |
| Hue connection settings | Keep the selected bridge address and pairing key locally to control that bridge. Treat profile/configuration exports containing connection settings as private. |
| Logs and crash reports | Keep troubleshooting records locally. They may contain device paths, serial numbers, executable paths, account names in paths, and error details. |

Most user data is stored under `%LOCALAPPDATA%\A1mAssist\OpenSynapse`. The machine-wide service also keeps configuration and diagnostic files under `%PROGRAMDATA%\OpenSynapse`. Downloaded device resources and update packages are cached locally.

## Network requests

External services receive the requests needed for the selected feature. As with other HTTP clients, they can see your IP address, request time, requested URL, and HTTP headers. A device resource URL or firmware search may identify a product model or product ID. These requests do not attach your saved profiles, recorded macros, or diagnostic bundles.

| Feature | Destination and behavior | Your control |
|---|---|---|
| Application updates | GitHub or Gitee APIs and release-download servers/CDNs provide version information and update packages. Installed builds enable automatic update checks by default. Automatic source selection can contact both hosts. | Turn off **Automatic updates** in Settings to stop automatic checks; manual checks remain available. You can select GitHub or Gitee as the update source. |
| Device artwork, layouts, and manifests | Razer services such as `apps.razer.com` and `app-assets.razer.com` provide device-specific resources. Missing resources may be fetched when the relevant device page or lighting view loads. | Cached resources are reused. There is no separate switch disabling every resource request; blocking these hosts can leave artwork or layouts unavailable. |
| Driver, component, and firmware tools | When you use the corresponding download/check action, OpenSynapse contacts the indicated GitHub, Razer, or Microsoft download service. Razer firmware support searches can use Razer's Algolia-hosted search with the product name. | Use these actions only when you want to check for or download the component. Opening an external support page uses your browser. |
| Philips Hue | Bridge discovery uses local-network SSDP and `discovery.meethue.com`. Pairing and lighting control communicate with your chosen bridge and use its application key. | Start discovery/pairing when needed; stop Hue output or remove the configured bridge to stop controlling it. |
| Website and support links | GitHub, Gitee, Razer, and other linked sites open in your browser when you select a link. | The browser and destination site's privacy settings apply. Uploading a file to a support site is a separate action you choose. |

Chroma REST listens on the local loopback interface (`127.0.0.1:54235`) for lighting commands from applications on the same computer. The Chroma SDK broker and hardware-control helpers also communicate locally; they do not upload diagnostic bundles to SignPath or the maintainers. SignPath is used by the project's build/signing process, not as an end-user telemetry service.

## Diagnostics and sharing

**Export logs** creates a ZIP on your computer. Depending on available components, it can include the diagnostic report, OpenSynapse application/crash logs, machine-service logs, Chroma broker logs, and existing Razer THX logs. Exporting does not upload the ZIP.

Review the archive before sharing it. Remove personal information, serial numbers, private paths, and credentials. Files or text you upload to a public issue are public; sharing a report with a maintainer gives that recipient a copy.

Macros can contain text, paths, and commands you configure. Any external program or network action you put in a macro follows that program's behavior; inspect imported macros before enabling them.

## Third-party services

The providers' policies apply when a feature contacts them or you open their websites:

- [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement) — releases, downloads, and issue hosting.
- [Gitee Privacy Policy](https://gitee.com/terms/privacy_terms) — the release mirror and update source.
- [Razer Customer Privacy Policy](https://www.razer.com/legal/customer-privacy-policy) — Razer resources, support searches, and downloads.
- [Algolia Privacy Policy](https://www.algolia.com/policies/privacy) — the hosted service used by Razer's firmware support search.
- [Microsoft Privacy Statement](https://privacy.microsoft.com/en-us/privacystatement) — Microsoft-hosted downloads and Windows services.
- [Signify Privacy](https://www.signify.com/global/privacy) — Philips Hue services.

## Removal and questions

Follow the [uninstall instructions](README.md#uninstall) to remove OpenSynapse. User profiles and logs are retained so an upgrade or reinstall does not erase them. After exiting and uninstalling, you can delete your OpenSynapse user-data folder if you no longer need it. Keep any recovery or profile backup you still need; data deletion is permanent. Separately saved exports, files shared with others, and drivers/components installed through their own installers are not removed by deleting this folder.

For questions, contact [A1mAssist](https://github.com/A1mAssist). Use a public issue only for information you intend to publish. Changes to the application's data handling should be reflected in this policy.
