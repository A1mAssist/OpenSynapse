# Code signing policy

Last updated: January 2, 2027.

This policy covers Windows binaries and installers published by [OpenSynapse](https://github.com/A1mAssist/OpenSynapse).

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## Signing status

OpenSynapse has been accepted into the SignPath Foundation program and test signing has succeeded. The certificate check on January 2, 2027 returned `CsrPending` for the production certificate. Version 1.8.4 is unsigned. Production signing requires SignPath's setup review and certificate provisioning. Test certificates are self-signed and do not provide Windows publisher trust.

Check the signing status on the download page for each release. On a production-signed file, Windows must show a valid signature from **SignPath Foundation**, with a timestamp.

## Responsibilities

| Role | Member | Responsibility |
|---|---|---|
| Authors / committers | [Xincan Liu (A1mAssist)](https://github.com/A1mAssist) | Maintain the source code, build scripts, and signing workflow. |
| Reviewers | [Xincan Liu (A1mAssist)](https://github.com/A1mAssist) | Review contributions from people without direct commit access, including changes to dependencies and build scripts, before merging. |
| Approvers | Xincan Liu (A1mAssist) | Review the source revision, build, and requested artifacts, and manually approve each production signing request in SignPath. |

These roles currently belong to the same maintainer. The **CI builds** account submits signing requests automatically; it is not an approver. Anyone assigned one of these roles must use multi-factor authentication for repository and SignPath access.

## Build and approval

- Production requests come from the repository's [SignPath signed build workflow](https://github.com/A1mAssist/OpenSynapse/blob/main/.github/workflows/build-release.yml), running on GitHub-hosted runners from the `main` branch.
- The production policy verifies the trusted build system and repository origin and requires manual approval. A completed build alone cannot authorize production signing.
- Sign the application binaries and slim uninstaller first. Package them into the MSI, sign that MSI, embed it in the setup wizard, then sign the wizard. The final check compares the embedded MSI with the signed input. Third-party binaries retain their existing signatures or remain unsigned; they are not re-signed as OpenSynapse binaries.
- Before approval, check that the selected source revision, product metadata, version, and artifacts belong to the intended release. Production output must pass the workflow's signature, signer, and timestamp checks.
- Release/download pages must link to this **Code signing policy** and distinguish unsigned, test-signed, and production-signed files.

## Privacy and system changes

Read the [Privacy policy](PRIVACY.md) for local data, network requests, optional integrations, and diagnostic sharing. OpenSynapse does not automatically upload profiles, macros, or diagnostic bundles to the project maintainers.

The [installation instructions](README.md#install) describe the machine-wide service and its privileges. Hardware, driver, startup, and power-management changes depend on the features you select. The [uninstall wizard](README.md#uninstall) keeps user profiles and logs by default.

## Questions

Contact the maintainer through the [project's GitHub page](https://github.com/A1mAssist). Do not post credentials, private logs, or device serial numbers in a public issue. The [SignPath Foundation conditions](https://signpath.org/terms.html) describe the program's requirements and how to report suspected misuse of its signatures.
