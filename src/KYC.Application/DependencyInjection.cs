using System.Reflection;
using FluentValidation;
using KYC.Application.Behaviors;
using KYC.Application.Cases;
using KYC.Application.Interfaces;
using KYC.Application.Services;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly()));
        services.AddScoped<SarSubmissionProcessor>();
        services.AddValidatorsFromAssemblyContaining<StartKycCaseCommandValidator>();
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddSingleton<DueDiligenceLevelEvaluator>();
        services.AddSingleton<PolicyComplianceValidator>();
        services.AddSingleton<SarEligibilityEvaluator>();

        // Orquestração agentic (fase 2): handlers especializados por AgentType fazem o trabalho real
        // via serviços de domínio (triagem, entity resolution, documentos, identidade, risco, relatório);
        // o executor dispatcha por task e persiste os artefactos de forma idempotente.
        services.AddScoped<AgentMaster>();
        services.AddScoped<IAgentTaskHandler, IntakeAgentHandler>();
        services.AddScoped<IAgentTaskHandler, EntityResolutionAgentHandler>();
        services.AddScoped<IAgentTaskHandler, ScreeningAgentHandler>();
        services.AddScoped<IAgentTaskHandler, DocumentsAgentHandler>();
        services.AddScoped<IAgentTaskHandler, IdentityAgentHandler>();
        services.AddScoped<IAgentTaskHandler, RiskComplianceAgentHandler>();
        services.AddScoped<IAgentTaskHandler, ReportAgentHandler>();
        services.AddScoped<IAgentTaskHandler, HumanReviewAgentHandler>();
        services.AddScoped<IAgentTaskExecutor, KycHarnessAgentExecutor>();
        return services;
    }
}
