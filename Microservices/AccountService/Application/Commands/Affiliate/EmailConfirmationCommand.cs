using MediatR;

namespace Ecosystem.AccountService.Application.Commands.Affiliate;

/// <param name="Code">What comes at the end of the link that is mailed.</param>
public record EmailConfirmationCommand(string Code) : IRequest<bool>;
