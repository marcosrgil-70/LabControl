using LabControl.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace LabControl.Infra;

/// <summary>
/// Revalida o cookie a cada request (docs/processos/P02-autenticacao-permissoes.md, D-31):
/// - usuário inativado, senha trocada, vínculo com a empresa desativado ou ADMIN_GLOBAL alterado perde a sessão na hora;
/// - vínculos, perfis ou permissões alterados (carimbo de segurança do banco diferente do cookie) recarregam empresa,
///   profissional e permissões na mesma request, sem pedir login — a permissão retirada já não vale na request seguinte
///   à gravação, e o usuário não perde o que estava fazendo;
/// - o bloqueio por tentativas NÃO derruba sessão aberta (senão errar a senha de alguém 5 vezes encerraria a sessão
///   dessa pessoa).
/// Cookie de outra execução do app é recusado: abrir o sistema depois de reiniciá-lo sempre pede login, mesmo que o
/// navegador tenha guardado o cookie (as chaves do Data Protection sobrevivem ao reinício).
/// </summary>
public sealed class ValidarSessao : CookieAuthenticationEvents
{
    /// <summary>Identifica esta execução do app; vai na claim <see cref="LabClaims.Instancia"/> no login.</summary>
    public static readonly string Instancia = Guid.NewGuid().ToString("N");

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var conta = context.HttpContext.RequestServices.GetRequiredService<ContaService>();
        var estado = principal?.FindFirst(LabClaims.Instancia)?.Value == Instancia
            ? await conta.ConferirSessaoAsync(principal)
            : EstadoSessao.Encerrar;

        if (estado == EstadoSessao.Recarregar)
        {
            var usuario = int.Parse(principal!.FindFirst(LabClaims.UsuarioId)!.Value);
            int? empresa = int.TryParse(principal.FindFirst(LabClaims.EmpresaId)?.Value, out var e) ? e : null;
            var nova = await conta.MontarIdentidadeAsync(usuario, empresa, gravarUltima: false);
            if (nova.Sucesso)
            {
                context.ReplacePrincipal(nova.Valor);
                context.ShouldRenew = true; // o navegador recebe o cookie novo nesta resposta
                return;
            }
            estado = EstadoSessao.Encerrar;
        }
        if (estado == EstadoSessao.Encerrar)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }
}
