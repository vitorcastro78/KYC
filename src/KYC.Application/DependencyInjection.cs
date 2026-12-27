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

        // Orquestração agentic: master determinístico + executor default (fase 2 liga handlers reais).
        services.AddScoped<AgentMaster>();
        services.AddSingleton<IAgentTaskExecutor, UnconfiguredAgentTaskExecutor>();
        return services;
    }
}
