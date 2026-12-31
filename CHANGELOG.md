# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## 1.0.0 (2026-12-31)


### Features

* **agent-master:** orquestração de agentes KYC — AgentMaster, fallback determinístico, regras de compliance (HM-01..HM-15), métricas e migrações AddAgentOrchestration ([31fe837](https://github.com/vitorcastro78/KYC/commit/31fe837a4bfa93958848c192408057acf30fb778))
* **agents:** fase 2 do plano eba88e49 — handlers especializados reais ([1eb3142](https://github.com/vitorcastro78/KYC/commit/1eb3142aefed504541f44ccf7d0247ed79b68dc7))
* ContextMemory-only LLM, docs packs, and release pipeline ([3fedead](https://github.com/vitorcastro78/KYC/commit/3fedead480654878a0dbc053e4fa186b5582c1d3))
* **llm:** inferência via harness CodeForge; ContextMemory deixa de ser gateway de LLM ([af8dab0](https://github.com/vitorcastro78/KYC/commit/af8dab0f76ad47a88fb8878b16419b4f74b1f102))


### Bug Fixes

* **agents:** correct AgentMaster log template (CA2017) that crashed case-start consumption ([d329f65](https://github.com/vitorcastro78/KYC/commit/d329f655bfa50c0812cd6d099af9aea9c9b3b0a3))
* baseline EF history after migration squash on existing DBs ([ec9bfc2](https://github.com/vitorcastro78/KYC/commit/ec9bfc2110d7f9506d137829a812166e3ea746b6))
* dump kyc-web container logs when deploy health fails ([cedc72e](https://github.com/vitorcastro78/KYC/commit/cedc72e3e694d1979f351e7e521ebd8d7f1bcb44))
* **edge:** nginx resolver para re-resolver kyc-web e eliminar 502 pós-reboot ([f493383](https://github.com/vitorcastro78/KYC/commit/f49338352601da7c381f4b38be161e833771de6a))
* **migrations:** add [DbContext] attribute so EF discovers FixScoringEngineConfigModelColumns ([60bc0b9](https://github.com/vitorcastro78/KYC/commit/60bc0b90b66bcea855fc45140985c29ef63a4e12))
* **migrations:** atributo [Migration] em FixScoringEngineConfigModelColumns (EF ignorava a migração manual) ([8c0e3c6](https://github.com/vitorcastro78/KYC/commit/8c0e3c680556d2614a67e7ee46c622d1e1825b2e))
* **migrations:** baselinar histórico Identity antes de MigrateAsync no --migrate-only (42P07 em bases antigas) ([7a7c48d](https://github.com/vitorcastro78/KYC/commit/7a7c48d79d8050d90c5f10c0f01f766f659d6e38))
* **persistence:** migrar drift de scoring_engine_configs para ModelName/ModelVersion ([538b723](https://github.com/vitorcastro78/KYC/commit/538b723c3cc7ba8b8ff120fb27d6c69405836631))
* restore audit immutability trigger and boot Docker on deploy ([40a5469](https://github.com/vitorcastro78/KYC/commit/40a54698f1660b6651608549c624ef9b6aa84c86))
* search and start Docker more robustly on self-hosted deploy ([95b3b56](https://github.com/vitorcastro78/KYC/commit/95b3b564e6cf3f2be0c2a30306dd0614c857e58b))
* stop applying EF migrations on application startup ([2b3a1ab](https://github.com/vitorcastro78/KYC/commit/2b3a1ab7c0866c748350045315fc1ec424fac849))
* **triage:** finalize case via deterministic pipeline before agentic run ([e976375](https://github.com/vitorcastro78/KYC/commit/e976375b846c37c9367a128b39f26d959a2b8199))
* use ASCII-only strings in deploy-local PowerShell ([84e217c](https://github.com/vitorcastro78/KYC/commit/84e217cf6cc7a486145ee7223ab47aad43904336))

## [0.0.1-beta] - Unreleased

### Added

- CodeForge harness (OpenAI-compatible LLM endpoint) as the sole LLM gateway (scoring, OCR vision, report wiki).
- Release pipeline: release-please, GHCR Docker images, Windows appliance, PyPI/npm SDKs, announce workflows.
- Canonical docs packs under `docs/pt|en|es/` with consolidated operations guide.

### Removed

- Local dual-LLM / Ollama / direct cloud LLM clients and report `pgvector` embeddings.
- Legacy docs root duplicates and operational satellite markdown files.
