# Reavaliação do plano eba88e49 — Gaps, erros e conflitos + plano de correção

> Data da revisão: 2026-12-27
> Base: código atual (`src/`, `tests/`) vs. `.CodeForge/plans/eba88e49.plan.md` e `.CodeForge/loop/agent-master.checks.md`.
> Baseline de compilação: `dotnet build kyc.sln` → **exit 0, 0 erros** (apenas avisos NU1902 em `Microsoft.Identity.Web`).
> Nota: os blueprints estão excluídos (desatualizados), conforme diretiva.

## 1. Metodologia

Comparação ponto a ponto entre:
- o que o plano declara estar feito (itens 1–7, todos `done` exceto 5 e 7 `skipped`);
- os checks de aceitação `AM-01..AM-08`, `FB-01..FB-08`, `HM-01..HM-15`, `SEC-01..SEC-02`, `OPS-01..OPS-02`, `E2E-01..E2E-10`;
- o código real de orquestração (`AgentMaster`, `AgentRun`, `AgentTask`, repositório, executors, hosted services, DI, migration, EF configs) e dos testes.

Classificação de severidade:
- **P0** — erro/lacuna clara, corrigível sem infraestrutura live.
- **P1** — exige decisão de design e/ou migration.
- **P2** — exige verificação com infraestrutura live (PostgreSQL/Ollama/RabbitMQ) ou ambiente dedicado.

## 2. Suma_executiva

O plano fecha 7/7, mas a honestidade do fecho está abaixo do real em três pontos:

1. **Os agentes especializados não executam trabalho real.** Só existe o `UnconfiguredAgentTaskExecutor` (falha explícita). O "agente master" é um esqueleto de orquestração; não há handlers que deleguem nos serviços de domínio (intake, entity resolution, screening, documentos, identidade, risco/compliance, relatório). Com `Agents:Enabled=true`, **todos** os casos falhariam.
2. **"O grafo termina sempre em HumanReview" é verdade estrutural, não operacional.** Com o executor default o run termina `Failed` e a task `HumanReview` nem chega a executar.
3. **Vários checks de aceitação não estão cumpridos pelo código** (AM-05 escalada do caso, AM-06 recovery no RabbitMQ, AM-07 idempotência na BD, AM-08 riqueza do audit, OPS-01 health/métricas, SEC-01 guard no executor).

Nada disto impõe a compilação (que está verde), mas há **conflitos entre alegação e comportamento** e **lacunas de conformidade** que devem ser corrigidos antes de qualquer homologação.

## 3. Gaps / erros / conflitos (com evidência)

### A. Conflitos alegação × comportamento

**G1 — Item 1 "done", mas sem agentes funcionais. [P1 · âmbito]**
- Evidência: `src/KYC.Application/DependencyInjection.cs:26` regista apenas `services.AddSingleton<IAgentTaskExecutor, UnconfiguredAgentTaskExecutor>()` com comentário "fase 2 liga handlers reais". `src/KYC.Application/Services/UnconfiguredAgentTaskExecutor.cs:19-20` falha sempre com `retryable: false`.
- Consequência: com a flag ligada, cada task falha → `ComputeFinalStatus` devolve `Failed` (`AgentMaster.cs:168-169`). O caso não avança.
- Correção: marcar item 1 como "orquestração concluída; handlers de agente = fase 2". Ligar executores reais num plano separado.

**G2 — "grafo termina sempre em HumanReview" excede o comportamento. [P1 · alegação]**
- Evidência: `tests/KYC.Application.Tests/AgentAutonomyTests.cs:44-51` só verifica a **estrutura** do grafo. Com executor default, `Intake` falha (não-retryable) → dependências nunca ficam prontas → run `Failed`; `HumanReview` não executa.
- Correção: corrigir a alegação no plano/wiki; ou (se desejado) garantir handoff real para revisão humana (ver G7).

**G3 — `HumanReview` modelado como task que o agente "executa/conclui". [P1 · design]**
- Evidência: `AgentMaster.BuildTaskGraph` (`AgentMaster.cs:189`) adiciona `HumanReview` como task; `RunTaskAsync` executa-a via executor; `tests/KYC.Web.Integration.Tests/AgentHomologationE2ETests.cs:29-35` usa `FakeExecutor` que a faz `Succeed` e afirma `AgentRunStatus.Completed`.
- Conflito com item 4: revisão humana não é algo que um agente conclui. Se um executor real "conclui" `HumanReview`, o que fez? Deveria **criar pedido de revisão / notificar um humano**, não terminar a task como sucesso.
- Correção (decisão de design): separar `HumanReview` de task de agente — modelar como terminal/handoff (estado do run `WaitingHuman` + pedido de revisão), não como task executada.

### B. Lacunas de conformidade (checks)

**G4 — AM-06: recovery só no consumer in-memory, ausente no RabbitMQ. [P0]**
- Evidência: `src/KYC.Infrastructure/Messaging/CaseStartedPipelineHostedService.cs:26-27` e `84-98` recuperam runs no arranque. `src/KYC.Infrastructure/Messaging/RabbitMqKycCaseConsumerHostedService.cs` **não** tem qualquer recuperação.
- Consequência: com `Messaging:Provider=RabbitMq`, runs `Pending`/`Running` interrompidos não são recuperados após restart.
- Correção: espelhar `RecoverStuckRunsAsync` no consumer RabbitMQ (chamado no arranque quando `Agents:Enabled`).

**G5 — AM-07: idempotência não reforçada na BD (corrida). [P1 · migration]**
- Evidência: `src/KYC.Infrastructure/Persistence/Configurations/AgentRunConfiguration.cs:14` usa `HasIndex(x => new { x.KycCaseId, x.Trigger })` **sem** `.IsUnique()`; a migration `20261227032238_AddAgentOrchestration.cs:69-72` cria índice não-único. `AgentMaster.CreateRunAsync` (`AgentMaster.cs:29-39`) faz check-then-add não atómico.
- Consequência: duas mensagens concorrentes para o mesmo caso+trigger podem criar runs duplicados.
- Correção: índice único **filtrado** (apenas estados ativos `Pending/Running/WaitingHuman`) via migration + tratar violação de unicidade; teste de concorrência.

**G6 — AM-08: audit de agente sem task ID, modelo/versão e prompt hash. [P0]**
- Evidência: `AgentMaster.AppendAuditAsync` (`AgentMaster.cs:192-199`) chama `AuditEntry.Create(caseId, action, "AgentMaster", "Agent", details)` **sem** o parâmetro `llmPromptHash` (que existe em `src/KYC.Domain/Entities/AuditEntry.cs:11,24`). As `details` não incluem o task ID. `AgentRun.PolicyVersion/ModelName/PromptHash/ScoringConfigVersion` **nunca são atribuídos** no código de produção (só aparecem em migrations/snapshot).
- Consequência: eventos de agente não cumprem AM-08 ("task ID, tentativa, modelo/versão e prompt hash quando aplicável"); a explainability Art. 22 do run fica incompleta.
- Correção: estender `AgentTaskOutcome` com `ModelName/PromptHash/PolicyVersion`; popular `AgentRun` a partir do outcome; incluir task ID nas `details`; passar `llmPromptHash` a `AuditEntry.Create`.

**G7 — AM-05 / escalada: caso não é movido para revisão humana no ciclo de vida. [P1]**
- Evidência: `AgentMaster` só anexa audit (`AgentEscalated`/`AgentRunCompleted`, `AgentMaster.cs:89-94`); não altera `KycCase.Status` para `UnderReview` nem notifica quando o run termina em `Failed`/`WaitingHuman`.
- Consequência: "caso para revisão humana" fica só como evento de audit; o caso pode ficar sem routed para um humano.
- Correção: ao final em `Failed`/`WaitingHuman`, transicionar o caso para `UnderReview` + notificação (ou documentar explicitamente quem trata).

**G8 — OPS-01: sem health check / métricas de agente. [P2]**
- Evidência: pesquisa em `src/KYC.Infrastructure/Health` não encontra `AgentMaster`/`AgentRun`/agent.
- Correção: health check do master + métricas de retries/fallback/escalação.

**G9 — SEC-01: guard só na superfície do `AgentMaster`, não no executor. [P1]**
- Evidência: `AgentAutonomyTests.cs:19-41` verifica que `AgentMaster` não tem `Approve/Reject/Sar/Freeze` e não depende de SAR/freeze/Mediator. Mas `IAgentTaskExecutor` é o ponto de extensão; um executor real **pode** chamar aprovação/SAR/congelamento. Não há guard no executor.
- Correção: documentar/impor que executores não invocam operações de decisão; considerar wrapper/guard na fase 2.

### C. Riscos de persistência não verificados (itens 5/7 bloqueados)

**G10 — `DependsOn` `List<Guid>` → `uuid[]` não verificado em runtime. [P2]**
- Evidência: `AgentTaskConfiguration.cs:22` mapeia `DependsOn` (`List<Guid>`) para `uuid[]` (migration linha 47). Nenhum teste de integração exercita `AgentOrchestrationRepository` contra PostgreSQL real; só o E2E gated `AgentHomologationE2ETests` (salta sem `KYC_DB_CONNECTION`).
- Risco: o Npgsql pode não mapear `List<Guid>` automaticamente para `uuid[]` sem conversor → erro de serialização em runtime. **Não verificável neste workspace.**
- Correção: teste de round-trip gated; se falhar, conversor explícito ou mudar para `Guid[]`.

**G11 — Persistência de agente nunca exercitada contra BD real. [P2]**
- Evidência: itens 5/7 `[-]` (bloqueio de infra). Migration, cascade delete, índice, navegação `IReadOnlyList<AgentTask>` — tudo não verificado em runtime.
- Correção: correr `AgentHomologationE2ETests` + teste de repositório com `KYC_DB_CONNECTION` definido.

### D. Qualidade de testes

**G12 — Fakes inconsistentes e duplicados. [P0]**
- Evidência: `AgentAutonomyTests.cs:92-93` `GetActiveRunByCaseAsync` ignora trigger/status (`Runs.FirstOrDefault(r => r.KycCaseId == caseId)`); `103-104` `GetRecoverableRunsAsync` devolve **todos** os runs. Os ficheiros `AgentMasterOrchestrationTests` e `AgentFallbackTests` filtram corretamente. Há 3 cópias de `InMemoryAgentOrchestrationRepository` + `FakeExecutor`.
- Consequência: incoência pode mascarar bugs; manutenção difícil.
- Correção: partilhar um fake comum com semântica idênt à do repositório real.

**G13 — `AgentComplianceRulesTests` testa validadores de domínio, não os agentes. [P1 · alegação]**
- Evidência: `AgentComplianceRulesTests.cs:14-17` instancia `PolicyComplianceValidator`, `DueDiligenceLevelEvaluator`, `SarEligibilityEvaluator` e testa regras de domínio. Não exercita agentes (que não fazem nada).
- Correção: marcar item 3 como "validado no domínio; agentes pendentes (fase 2)".

## 4. Plano de correção (priorizado)

### P0 — corrigir já (sem infra live)

- **C1 (G4):** adicionar recuperação de runs no `RabbitMqKycCaseConsumerHostedService` (espelhar `CaseStartedPipelineHostedService.RecoverStuckRunsAsync`), chamada no arranque quando `Agents:Enabled`.
  - Aceitação: código compila; recuperação chamada no consumer RabbitMQ; teste unitário (fake) confirma que runs `Pending/Running` são reexecutados.
- **C2 (G6):** enriquecer audit de agente — incluir task ID nas `details`, passar `llmPromptHash` a `AuditEntry.Create`, popular `AgentRun.ModelName/PromptHash/PolicyVersion/ScoringConfigVersion` a partir de `AgentTaskOutcome` (estender o record com campos opcionais).
  - Aceitação: audit de agente contém task ID e prompt hash quando disponíveis; `AgentRun` metadata persistida; testes atualizados verdes.
- **C3 (G12):** unificar os fakes de teste num único `InMemoryAgentOrchestrationRepository` partilhado com a mesma semântica do repositório real (filtro por trigger+estado; recuperáveis = Pending/Running).
  - Aceitação: um único fake partilhado; testes verdes.

### P1 — exige decisão de design / migration

- **C4 (G5):** migration com índice único filtrado em `agent_runs (KycCaseId, Trigger) WHERE Status IN (0,1,2)` + tratamento de violação de unicidade em `CreateRunAsync`.
  - Aceitação: duas criações concorrentes produzem um único run ativo; teste de concorrência (gated para BD real).
- **C5 (G7):** ao final do run em `Failed`/`WaitingHuman`, transicionar `KycCase` para `UnderReview` e notificar.
  - Aceitação: caso escalado fica `UnderReview` + audit; teste de domínio/aplicação.
- **C6 (G3 + G2):** decidir o modelo de `HumanReview` — handoff (não task de agente). Ajustar grafo, `ComputeFinalStatus` e testes; corrigir a alegação "termina sempre em HumanReview".
  - Aceitação: run termina em `WaitingHuman` com pedido de revisão; sem task de agente a "concluir" revisão humana.
- **C7 (G1 + G13):** corrigir a honestidade do plano/wiki — item 1 = "orquestração concluída, handlers fase 2"; item 3 = "domínio validado, agentes pendentes". Ligar executores reais num plano separado.
  - Aceitação: wiki task-plan reflete o estado real.
- **C8 (G9):** definir guard para executores (não invocam decisão) e documentar.

### P2 — requer infra live / ambiente dedicado

- **C9 (G10/G11):** teste de round-trip de `AgentOrchestrationRepository` contra PostgreSQL (`KYC_DB_CONNECTION`); validar `List<Guid>`→`uuid[]`, cascade, índice, navegação. Se o mapeamento falhar, conversor explícito ou `Guid[]`.
- **C10 (G8):** health check do master + métricas de retries/fallback/escalação em `/health`.
- **C11:** cenários E2E 1–10 e pen test (já gated; exigem Docker/PostgreSQL/Ollama/UI dedicados).

## 5. O que permanece bloqueado (honesto)

- **C9/C11** dependem de PostgreSQL/Ollama/RabbitMQ/UI dedicados, indisponíveis neste workspace (`docker` não encontrado, nada em 5432). Os testes gated e scripts estão prontos para correr com `KYC_DB_CONNECTION` definido.
- **Ligar executores reais de agente (fase 2)** é trabalho de âmbito separado, não um "erro" a corrigir agora; o esqueleto de orquestração está correto e fail-closed.

## 6. Verificação

- Baseline: `dotnet build kyc.sln` verde (confirmado nesta revisão).
- Após correções P0/P1: `dotnet test` deve continuar verde; os testes gated só correm com infra live.
- Cada correção P0/P1 inclui um teste que a prova sem depender de infra externa.