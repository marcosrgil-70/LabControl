using System.Data;
using System.Net;
using LabControl.Models;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace LabControl.Tests;

/// <summary>
/// Auditoria SABOTADOR da pendência 10 / D-31 (carimbo de segurança), 26/11/2026.
/// Os triggers novos fazem a gravação em USUARIOS_EMPRESAS, USUARIOS_PERFIS e PERFIS_PERMISSOES travar também a linha
/// do USUARIO (e, no caso de PERFIS_PERMISSOES/PERFIS, ler USUARIOS_PERFIS com trava compartilhada). A T02 trava o
/// USUARIO primeiro (UPDATE dos dados) e depois os vínculos: ordem invertida → deadlock que antes não existia.
/// Conexões próprias em READ COMMITTED (como a aplicação), espera de trava curta.
/// </summary>
public class AuditoriaCarimboSegurancaTests(AppWeb app) : IClassFixture<AppWeb>
{
    /// <summary>
    /// T02 (admin altera o nome do usuário e retira um perfil dele) em paralelo com a T04 (outro admin grava a matriz
    /// do mesmo perfil). Esperado: uma espera pela outra, sem deadlock.
    /// </summary>
    [Fact]
    public async Task Matriz_da_T04_em_paralelo_com_T02_retirando_o_perfil_nao_da_deadlock()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        var perfil = await c.Db.UsuariosPerfis.AsNoTracking().Where(up => up.IdUsuarios == usu.IdUsuarios).Select(up => up.IdPerfis).SingleAsync();
        var extra = await c.Db.Permissoes.AsNoTracking().Where(p => p.Codigo == "USUARIOS.INCLUIR").Select(p => p.IdPermissoes).SingleAsync();

        await using var t02 = await AbrirAsync();
        await ExecutarAsync(t02, $"UPDATE USUARIOS SET NOME = 'NOME ALTERADO NA T02' WHERE ID_USUARIOS = {usu.IdUsuarios}");

        // T04: inclui uma permissão no perfil (TG_PERFPERM_AI → UPDATE USUARIOS ... IN (SELECT ... USUARIOS_PERFIS))
        var t04 = Task.Run(async () =>
        {
            await using var con = await AbrirAsync();
            await ExecutarAsync(con, $"INSERT INTO PERFIS_PERMISSOES (ID_PERFIS, ID_PERMISSOES) VALUES ({perfil}, {extra})");
            await con.Tx.CommitAsync();
        });
        await Task.Delay(800); // a T04 já está esperando a linha do usuário

        Exception? erroT02 = null;
        try
        {
            await ExecutarAsync(t02, $"DELETE FROM USUARIOS_PERFIS WHERE ID_USUARIOS = {usu.IdUsuarios} AND ID_PERFIS = {perfil}");
            await t02.Tx.CommitAsync();
        }
        catch (MySqlException ex) { erroT02 = ex; }
        Exception? erroT04 = null;
        try { await t04; } catch (MySqlException ex) { erroT04 = ex; }

        Assert.True(erroT02 is null && erroT04 is null, $"T02: {erroT02?.Message} | T04: {erroT04?.Message}");
    }

    /// <summary>
    /// T02 (admin altera o nome e o vínculo do usuário) em paralelo com a T13 (profissional ligado ao mesmo usuário,
    /// VinculoUsuarioProfissionalService.VincularAsync, UPDATE em USUARIOS_EMPRESAS). Esperado: sem deadlock.
    /// Ordem real da T02 (UsuarioService.AlterarAsync, log do EF em 26/11/2026), num lote só e dentro da transação:
    /// "UPDATE USUARIOS SET NOME ..." e depois "UPDATE USUARIOS_EMPRESAS SET PADRAO ...". A T13 trava
    /// USUARIOS_EMPRESAS e, pelo TG_USUEMP_AU, quer USUARIOS: ordem inversa — dava 1213 antes da correção.
    /// Correção (D-31, Infra/TravaUsuarios.cs): o serviço da T13 trava antes a linha do usuário, então espera a T02.
    /// </summary>
    [Fact]
    public async Task Vinculo_da_T13_em_paralelo_com_T02_do_mesmo_usuario_nao_da_deadlock()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas);
        var emp = c.Empresa.IdEmpresas;

        await using var t02 = await AbrirAsync();
        await ExecutarAsync(t02, $"UPDATE USUARIOS SET NOME = 'NOME ALTERADO NA T02' WHERE ID_USUARIOS = {usu.IdUsuarios}");

        // T13 pelo serviço real (VincularAsync abre a transação e trava o usuário antes do vínculo)
        var t13 = Task.Run(async () =>
        {
            await using var db = await BancoTeste.NovoContextoAsync(c.Ativa);
            await db.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 6");
            var r = await new Services.VinculoUsuarioProfissionalService(db, c.Ativa).VincularAsync(usu.IdUsuarios, emp, null);
            Assert.True(r.Sucesso, r.Mensagem);
        });
        await Task.Delay(800);

        Exception? erroT02 = null;
        try
        {
            await ExecutarAsync(t02, $"UPDATE USUARIOS_EMPRESAS SET ATIVO = 1, PADRAO = 0 WHERE ID_USUARIOS = {usu.IdUsuarios} AND ID_EMPRESAS = {emp}");
            await t02.Tx.CommitAsync();
        }
        catch (MySqlException ex) { erroT02 = ex; }
        Exception? erroT13 = null;
        try { await t13; } catch (Exception ex) { erroT13 = ex; }

        Assert.True(erroT02 is null && erroT13 is null, $"T02: {erroT02?.Message} | T13: {erroT13?.Message}");
    }

    /// <summary>A recarga grava o cookie novo na mesma resposta; a request seguinte não recarrega de novo (proteção).</summary>
    [Fact]
    public async Task Recarga_regrava_o_cookie_uma_vez()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        using var web = app.Cliente();
        await web.EntrarAsync(usu.Login);
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/Usuarios")).StatusCode);

        var perfil = await c.Db.UsuariosPerfis.AsNoTracking().Where(up => up.IdUsuarios == usu.IdUsuarios).Select(up => up.IdPerfis).SingleAsync();
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE PERFIS SET ATIVO = 0 WHERE ID_PERFIS = {perfil}");

        var primeira = await web.GetAsync("/");
        Assert.True(primeira.Headers.TryGetValues("Set-Cookie", out var novos) && novos.Any(v => v.StartsWith("LabControl.Auth")),
            "a resposta da recarga deveria trazer o cookie novo");
        var segunda = await web.GetAsync("/");
        Assert.False(segunda.Headers.TryGetValues("Set-Cookie", out var outros) && outros.Any(v => v.StartsWith("LabControl.Auth")),
            "a request seguinte não deveria recarregar de novo");
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync("/Usuarios")).StatusCode);
    }

    /// <summary>Várias requests (AJAX) ao mesmo tempo com o cookie antigo: todas recarregam e respondem certo (proteção).</summary>
    [Fact]
    public async Task Requests_paralelas_durante_a_recarga_respondem_todas_com_a_permissao_nova()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        using var web = app.Cliente();
        await web.EntrarAsync(usu.Login);
        var perfil = await c.Db.UsuariosPerfis.AsNoTracking().Where(up => up.IdUsuarios == usu.IdUsuarios).Select(up => up.IdPerfis).SingleAsync();
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM PERFIS_PERMISSOES WHERE ID_PERFIS = {perfil}");

        var respostas = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => web.GetAsync("/Usuarios")));
        Assert.All(respostas, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/")).StatusCode);
    }

    private sealed record Conexao(MySqlConnection Con, MySqlTransaction Tx) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await Tx.RollbackAsync(); } catch (InvalidOperationException) { } catch (MySqlException) { }
            await Con.DisposeAsync();
        }
    }

    private static async Task<Conexao> AbrirAsync()
    {
        var con = new MySqlConnection(BancoTeste.ConnectionString);
        await con.OpenAsync();
        await using (var cmd = new MySqlCommand("SET SESSION innodb_lock_wait_timeout = 6", con)) await cmd.ExecuteNonQueryAsync();
        return new Conexao(con, await con.BeginTransactionAsync(IsolationLevel.ReadCommitted));
    }

    private static async Task ExecutarAsync(Conexao c, string sql)
    {
        await using var cmd = new MySqlCommand(sql, c.Con, c.Tx);
        await cmd.ExecuteNonQueryAsync();
    }
}
