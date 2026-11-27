using System.Net;
using System.Security.Claims;
using LabControl.Infra;
using LabControl.Models;
using LabControl.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LabControl.Tests;

/// <summary>
/// Pendência 10 / D-31: carimbo de segurança (<c>USUARIOS.CARIMBO_SEGURANCA</c>). Mudou vínculo, perfil ou permissão →
/// a sessão aberta recarrega as permissões na request seguinte, sem novo login; senha trocada → a sessão cai.
/// </summary>
public class CarimboSegurancaTests(AppWeb app) : IClassFixture<AppWeb>
{
    private static Task<int> CarimboAsync(Cenario c, int idUsuario) =>
        c.Db.Usuarios.AsNoTracking().Where(u => u.IdUsuarios == idUsuario).Select(u => u.CarimboSeguranca).SingleAsync();

    private static Task<int> PerfilDoUsuarioAsync(Cenario c, int idUsuario) =>
        c.Db.UsuariosPerfis.AsNoTracking().Where(up => up.IdUsuarios == idUsuario).Select(up => up.IdPerfis).SingleAsync();

    [Fact]
    public async Task Permissao_retirada_do_perfil_vale_na_request_seguinte_sem_novo_login()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        using var web = app.Cliente();
        Assert.Equal("/", (await web.EntrarAsync(usu.Login)).Destino());
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/Usuarios")).StatusCode);

        var perfil = await PerfilDoUsuarioAsync(c, usu.IdUsuarios);
        var antes = await CarimboAsync(c, usu.IdUsuarios);
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM PERFIS_PERMISSOES WHERE ID_PERFIS = {perfil}");
        Assert.True(await CarimboAsync(c, usu.IdUsuarios) > antes);

        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync("/Usuarios")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/")).StatusCode); // continua logado

        // permissão dada de volta: também sem novo login
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO PERFIS_PERMISSOES (ID_PERFIS, ID_PERMISSOES)
            SELECT {perfil}, ID_PERMISSOES FROM PERMISSOES WHERE CODIGO = 'USUARIOS.CONSULTAR'
            """);
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/Usuarios")).StatusCode);
    }

    [Fact]
    public async Task Perfil_retirado_do_usuario_ou_inativado_recarrega_as_permissoes()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        var perfil = await PerfilDoUsuarioAsync(c, usu.IdUsuarios);
        using var web = app.Cliente();
        await web.EntrarAsync(usu.Login);
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/Usuarios")).StatusCode);

        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE PERFIS SET ATIVO = 0 WHERE ID_PERFIS = {perfil}");
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync("/Usuarios")).StatusCode);
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE PERFIS SET ATIVO = 1 WHERE ID_PERFIS = {perfil}");
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/Usuarios")).StatusCode);

        // só o nome do perfil: o carimbo não muda
        var antes = await CarimboAsync(c, usu.IdUsuarios);
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE PERFIS SET DESCRICAO = 'outra' WHERE ID_PERFIS = {perfil}");
        Assert.Equal(antes, await CarimboAsync(c, usu.IdUsuarios));

        await c.Db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM USUARIOS_PERFIS WHERE ID_USUARIOS = {usu.IdUsuarios}");
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync("/Usuarios")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Profissional_do_vinculo_trocado_aparece_sem_novo_login_e_vinculo_inativo_encerra()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas); // sem profissional
        using var web = app.Cliente();
        await web.EntrarAsync(usu.Login);
        Assert.Contains("sem profissional vinculado", await (await web.GetAsync("/")).HtmlAsync());

        await c.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE USUARIOS_EMPRESAS SET ID_ENTIDADES_FUNC = {c.Ativa.ProfissionalId} WHERE ID_USUARIOS = {usu.IdUsuarios}");
        Assert.DoesNotContain("sem profissional vinculado", await (await web.GetAsync("/")).HtmlAsync());

        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE USUARIOS_EMPRESAS SET ATIVO = 0 WHERE ID_USUARIOS = {usu.IdUsuarios}");
        Assert.StartsWith("https://localhost/Conta/Login", (await web.GetAsync("/")).Destino());
    }

    [Fact]
    public async Task Senha_trocada_por_outro_encerra_a_sessao_e_a_propria_troca_mantem_esta()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas);
        using var outra = app.Cliente();
        using var esta = app.Cliente();
        await outra.EntrarAsync(usu.Login);
        await esta.EntrarAsync(usu.Login);

        // a própria troca: esta sessão continua, a outra (por exemplo, num computador esquecido aberto) cai
        var troca = await esta.PostarAsync("/Conta/TrocarSenha", "/Conta/TrocarSenha",
            ("SenhaAtual", UsuariosTeste.Senha), ("NovaSenha", "NovaSenha1"), ("Confirmacao", "NovaSenha1"));
        Assert.Equal("/", troca.Destino());
        Assert.Equal(HttpStatusCode.OK, (await esta.GetAsync("/")).StatusCode);
        Assert.StartsWith("https://localhost/Conta/Login", (await outra.GetAsync("/")).Destino());

        // senha provisória dada pelo administrador (T02): a sessão aberta cai
        await c.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE USUARIOS SET SENHA_HASH = {ContaService.GerarHash("Provisoria1")} WHERE ID_USUARIOS = {usu.IdUsuarios}");
        Assert.StartsWith("https://localhost/Conta/Login", (await esta.GetAsync("/")).Destino());
    }

    [Fact]
    public async Task Cookie_sem_as_claims_de_conferencia_ou_com_carimbo_adulterado()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas);
        var atual = (await UsuariosTeste.Servico(c.Db, c.Ativa).MontarIdentidadeAsync(usu.IdUsuarios, c.Empresa.IdEmpresas)).Valor;
        Assert.Equal(EstadoSessao.Valida, await ConferirAsync(atual));

        Assert.Equal(EstadoSessao.Encerrar, await ConferirAsync(Sem(atual, LabClaims.Carimbo)));
        Assert.Equal(EstadoSessao.Encerrar, await ConferirAsync(Sem(atual, LabClaims.Senha)));
        Assert.Equal(EstadoSessao.Encerrar, await ConferirAsync(Trocar(atual, LabClaims.Senha, "0000000000000000")));
        Assert.Equal(EstadoSessao.Encerrar, await ConferirAsync(Trocar(atual, LabClaims.Carimbo, "x")));
        // carimbo diferente (antigo ou adulterado): nunca aceito como está — as claims são remontadas do banco
        Assert.Equal(EstadoSessao.Recarregar, await ConferirAsync(Trocar(atual, LabClaims.Carimbo, "-1")));

        // a recarga devolve as claims do banco, inclusive o carimbo atual (e não o adulterado)
        var ctx = await ValidarAsync(Trocar(atual, LabClaims.Carimbo, "-1"));
        Assert.True(ctx.ShouldRenew);
        Assert.Equal((await CarimboAsync(c, usu.IdUsuarios)).ToString(), ctx.Principal!.FindFirst(LabClaims.Carimbo)!.Value);
        Assert.Equal(c.Empresa.IdEmpresas.ToString(), ctx.Principal.FindFirst(LabClaims.EmpresaId)!.Value);
    }

    [Fact]
    public async Task Recarga_sem_acesso_a_empresa_encerra()
    {
        // admin global rebaixado no meio: o ADMIN_GLOBAL diferente encerra antes de recarregar
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync(adminGlobal: true); // sem vínculo: entra na empresa por ser global
        var atual = (await UsuariosTeste.Servico(c.Db, c.Ativa).MontarIdentidadeAsync(usu.IdUsuarios, c.Empresa.IdEmpresas)).Valor;
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE USUARIOS SET ADMIN_GLOBAL = 0 WHERE ID_USUARIOS = {usu.IdUsuarios}");
        var ctx = await ValidarAsync(Trocar(atual, LabClaims.Carimbo, "-1"));
        Assert.Null(ctx.Principal);
    }

    private static ClaimsPrincipal Sem(ClaimsPrincipal p, string tipo) =>
        new(new ClaimsIdentity(p.Claims.Where(x => x.Type != tipo), CookieAuthenticationDefaults.AuthenticationScheme));

    private static ClaimsPrincipal Trocar(ClaimsPrincipal p, string tipo, string valor) =>
        new(new ClaimsIdentity(p.Claims.Where(x => x.Type != tipo).Append(new Claim(tipo, valor)), CookieAuthenticationDefaults.AuthenticationScheme));

    private async Task<EstadoSessao> ConferirAsync(ClaimsPrincipal p)
    {
        using var escopo = app.Services.CreateScope();
        return await escopo.ServiceProvider.GetRequiredService<ContaService>().ConferirSessaoAsync(p);
    }

    private async Task<CookieValidatePrincipalContext> ValidarAsync(ClaimsPrincipal principal)
    {
        var escopo = app.Services.CreateScope(); // a sessão do teste usa o contexto depois do retorno
        var http = new DefaultHttpContext { RequestServices = escopo.ServiceProvider };
        var esquema = new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));
        var ctx = new CookieValidatePrincipalContext(http, esquema, new CookieAuthenticationOptions(), new AuthenticationTicket(principal, esquema.Name));
        await new ValidarSessao().ValidatePrincipal(ctx);
        return ctx;
    }
}
