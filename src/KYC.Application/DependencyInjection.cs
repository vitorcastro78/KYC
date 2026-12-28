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

        // Orquestração agentic: master determinístico + executor via harness CodeForge (.NET) para
        // triagem/análise das tasks; degradando com escalamento humano quando o LLM está indisponível.
        services.AddScoped<AgentMaster>();
        services.AddScoped<IAgentTaskExecutor, KycHarnessAgentExecutor>();
        return services;
    }
}
