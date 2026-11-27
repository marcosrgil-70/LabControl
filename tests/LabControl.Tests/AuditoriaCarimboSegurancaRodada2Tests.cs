using System.Data;
using System.Net;
using LabControl.Infra;
using LabControl.Models;
using LabControl.Services;
using LabControl.ViewModels;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace LabControl.Tests;

/// <summary>
/// Auditoria SABOTADOR da pendência 10 / D-31, rodada 2 (26/11/2026): a trava nova de USUARIOS
/// (Infra/TravaUsuarios.cs) antes dos vínculos/perfis não pode criar outro ciclo com a T04 (PERFIS/PERFIS_PERMISSOES,
/// cujos triggers querem USUARIOS) e a transação própria do VincularAsync tem de ser desfeita quando a validação falha.
/// Conexões próprias em READ COMMITTED (como a aplicação), espera de trava curta.
/// </summary>
public class AuditoriaCarimboSegurancaRodada2Tests(AppWeb app) : IClassFixture<AppWeb>
{
    /// <summary>
    /// T02 trava o usuário e retira o perfil P dele; a T04 real (PerfilService.AlterarAsync) inativa P e muda a matriz
    /// (TG_PERFIS_AU e TG_PERFPERM_* querem a linha do usuário); a T02 continua dando outro perfil e mexendo no vínculo.
    /// Esperado: a T04 espera a T02, sem deadlock.
    /// </summary>
    [Fact]
    public async Task T04_real_inativando_o_perfil_em_paralelo_com_T02_que_trava_o_usuario_nao_da_deadlock()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        var p = await PerfilDoUsuarioAsync(c, usu);
        var q = await NovoPerfilAsync(c, "PRODUTOS.CONSULTAR");
        var emp = c.Empresa.IdEmpresas;

        await using var t02 = await AbrirAsync();
        await ExecutarAsync(t02, $"SELECT ID_USUARIOS FROM USUARIOS WHERE ID_USUARIOS = {usu.IdUsuarios} FOR UPDATE");
        await ExecutarAsync(t02, $"DELETE FROM USUARIOS_PERFIS WHERE ID_USUARIOS = {usu.IdUsuarios} AND ID_PERFIS = {p}");

        var t04 = Task.Run(async () =>
        {
            await using var db = await BancoTeste.NovoContextoAsync(c.Ativa);
            await db.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 6");
            var s = new PerfilService(db, c.Ativa);
            var vm = (await s.CarregarAsync(p))!;
            vm.Ativo = false;
            vm.Permissoes = [await IdPermissaoAsync(db, "USUARIOS.INCLUIR")]; // entra INCLUIR (o serviço mantém o CONSULTAR da tela)
            var r = await s.AlterarAsync(vm);
            Assert.True(r.Sucesso, r.Mensagem);
        });
        await Task.Delay(800); // a T04 já está esperando a linha do usuário
        Assert.False(t04.IsCompleted, "a T04 deveria estar esperando a trava da T02");

        Exception? erroT02 = null;
        try
        {
            await ExecutarAsync(t02, $"INSERT INTO USUARIOS_PERFIS (ID_USUARIOS, ID_EMPRESAS, ID_PERFIS) VALUES ({usu.IdUsuarios}, {emp}, {q})");
            await ExecutarAsync(t02, $"UPDATE USUARIOS_EMPRESAS SET PADRAO = 1 WHERE ID_USUARIOS = {usu.IdUsuarios} AND ID_EMPRESAS = {emp}");
            await t02.Tx.CommitAsync();
        }
        catch (MySqlException ex) { erroT02 = ex; }
        Exception? erroT04 = null;
        try { await t04; } catch (Exception ex) { erroT04 = ex; }

        Assert.True(erroT02 is null && erroT04 is null, $"T02: {erroT02?.Message} | T04: {erroT04?.Message}");
    }

    /// <summary>
    /// Ordem inversa: a T04 (SQL) inativa P e grava a matriz, já com a linha do usuário travada pelos triggers; a T02
    /// real (UsuarioService.AlterarAsync) troca o perfil do mesmo usuário e espera na TravaUsuarios. Esperado: sem
    /// deadlock, e a T02 grava depois do commit da T04.
    /// </summary>
    [Fact]
    public async Task T02_real_em_paralelo_com_T04_que_ja_travou_o_perfil_nao_da_deadlock()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        var p = await PerfilDoUsuarioAsync(c, usu);
        var q = await NovoPerfilAsync(c, "PRODUTOS.CONSULTAR");
        var extra = await IdPermissaoAsync(c.Db, "USUARIOS.INCLUIR");

        await using var t04 = await AbrirAsync();
        await ExecutarAsync(t04, $"UPDATE PERFIS SET ATIVO = 0 WHERE ID_PERFIS = {p}");
        await ExecutarAsync(t04, $"INSERT INTO PERFIS_PERMISSOES (ID_PERFIS, ID_PERMISSOES) VALUES ({p}, {extra})");

        var global = new EmpresaFixa { EmpresaId = c.Empresa.IdEmpresas, UsuarioId = c.Ativa.UsuarioId, AdminGlobal = true };
        var t02 = Task.Run(async () =>
        {
            await using var db = await BancoTeste.NovoContextoAsync(global);
            await db.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 6");
            var s = new UsuarioService(db, global, new VinculoUsuarioProfissionalService(db, global));
            var vm = (await s.CarregarAsync(usu.IdUsuarios))!;
            vm.Nome = "NOME ALTERADO NA T02";
            var linha = vm.Empresas.Single(e => e.IdEmpresa == c.Empresa.IdEmpresas);
            linha.Perfis = [q];
            var r = await s.AlterarAsync(vm);
            Assert.True(r.Sucesso, r.Mensagem);
        });
        await Task.Delay(800); // a T02 já está esperando a linha do usuário
        Assert.False(t02.IsCompleted, "a T02 deveria estar esperando a trava da T04");

        Exception? erroT04 = null;
        try
        {
            await ExecutarAsync(t04, $"DELETE FROM PERFIS_PERMISSOES WHERE ID_PERFIS = {p} AND ID_PERMISSOES = {extra}");
            await t04.Tx.CommitAsync();
        }
        catch (MySqlException ex) { erroT04 = ex; }
        Exception? erroT02 = null;
        try { await t02; } catch (Exception ex) { erroT02 = ex; }

        Assert.True(erroT02 is null && erroT04 is null, $"T02: {erroT02?.Message} | T04: {erroT04?.Message}");
        Assert.Equal([q], await c.Db.UsuariosPerfis.AsNoTracking().Where(up => up.IdUsuarios == usu.IdUsuarios).Select(up => up.IdPerfis).ToListAsync());
    }

    /// <summary>
    /// T02 dá o perfil P a um usuário que ainda não o tem (INSERT em USUARIOS_PERFIS → trava compartilhada em PERFIS
    /// pela FK) enquanto a T04 real inativa P (UPDATE PERFIS quer a trava exclusiva). Esperado: sem deadlock.
    /// </summary>
    [Fact]
    public async Task T02_dando_o_perfil_em_paralelo_com_T04_real_inativando_o_mesmo_perfil_nao_da_deadlock()
    {
        await using var c = await Cenario.CriarAsync();
        var dono = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR"); // já tem P
        var p = await PerfilDoUsuarioAsync(c, dono);
        var novo = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(novo.IdUsuarios, c.Empresa.IdEmpresas);

        await using var t02 = await AbrirAsync();
        await ExecutarAsync(t02, $"SELECT ID_USUARIOS FROM USUARIOS WHERE ID_USUARIOS = {novo.IdUsuarios} FOR UPDATE");
        await ExecutarAsync(t02, $"INSERT INTO USUARIOS_PERFIS (ID_USUARIOS, ID_EMPRESAS, ID_PERFIS) VALUES ({novo.IdUsuarios}, {c.Empresa.IdEmpresas}, {p})");

        var t04 = Task.Run(async () =>
        {
            await using var db = await BancoTeste.NovoContextoAsync(c.Ativa);
            await db.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 6");
            var s = new PerfilService(db, c.Ativa);
            var vm = (await s.CarregarAsync(p))!;
            vm.Ativo = false;
            var r = await s.AlterarAsync(vm);
            Assert.True(r.Sucesso, r.Mensagem);
        });
        await Task.Delay(800);
        Assert.False(t04.IsCompleted, "a T04 deveria estar esperando a trava compartilhada da T02 em PERFIS");

        Exception? erroT02 = null;
        try
        {
            await ExecutarAsync(t02, $"UPDATE USUARIOS_EMPRESAS SET PADRAO = 1 WHERE ID_USUARIOS = {novo.IdUsuarios} AND ID_EMPRESAS = {c.Empresa.IdEmpresas}");
            await t02.Tx.CommitAsync();
        }
        catch (MySqlException ex) { erroT02 = ex; }
        Exception? erroT04 = null;
        try { await t04; } catch (Exception ex) { erroT04 = ex; }

        Assert.True(erroT02 is null && erroT04 is null, $"T02: {erroT02?.Message} | T04: {erroT04?.Message}");
        // a inativação veio depois da entrega do perfil: o carimbo do usuário novo também mudou (perfil + inativação)
        var carimbo = await c.Db.Usuarios.AsNoTracking().Where(u => u.IdUsuarios == novo.IdUsuarios).Select(u => u.CarimboSeguranca).SingleAsync();
        Assert.True(carimbo >= 3, $"carimbo {carimbo}"); // vínculo + perfil + inativação do perfil
    }

    /// <summary>VincularAsync fora de transação: grava e confirma (outra conexão vê) e não deixa transação aberta.</summary>
    [Fact]
    public async Task VincularAsync_sem_transacao_grava_e_fecha_a_propria_transacao()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas);
        await using var db = await BancoTeste.NovoContextoAsync(c.Ativa);

        var r = await new VinculoUsuarioProfissionalService(db, c.Ativa).VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas, c.Ativa.ProfissionalId);

        Assert.True(r.Sucesso, r.Mensagem);
        Assert.Null(db.Database.CurrentTransaction);
        await using var outra = await BancoTeste.NovoContextoAsync(c.Ativa);
        Assert.Equal(c.Ativa.ProfissionalId, await outra.UsuariosEmpresas.AsNoTracking()
            .Where(v => v.IdUsuarios == usu.IdUsuarios && v.IdEmpresas == c.Empresa.IdEmpresas).Select(v => v.IdEntidadesFunc).SingleAsync());
        await LinhaLivreAsync(usu.IdUsuarios);
    }

    /// <summary>
    /// VincularAsync fora de transação com a validação recusando (profissional inexistente; usuário sem acesso à empresa):
    /// devolve a mensagem, desfaz a transação própria e solta a trava do usuário (outra conexão trava com NOWAIT).
    /// </summary>
    [Fact]
    public async Task VincularAsync_recusado_desfaz_a_transacao_e_solta_a_trava()
    {
        await using var c = await Cenario.CriarAsync();
        await using var outraEmpresa = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas);
        var antes = await c.Db.Usuarios.AsNoTracking().Where(u => u.IdUsuarios == usu.IdUsuarios).Select(u => u.CarimboSeguranca).SingleAsync();
        await using var db = await BancoTeste.NovoContextoAsync(c.Ativa);
        var s = new VinculoUsuarioProfissionalService(db, c.Ativa);

        var invalido = await s.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas, 999_999_999);
        Assert.False(invalido.Sucesso);
        Assert.Null(db.Database.CurrentTransaction);
        await LinhaLivreAsync(usu.IdUsuarios);

        var semAcesso = await s.VincularAsync(usu.IdUsuarios, outraEmpresa.Empresa.IdEmpresas, null);
        Assert.Equal("O usuário não tem acesso a esta empresa.", semAcesso.Mensagem);
        Assert.Null(db.Database.CurrentTransaction);
        await LinhaLivreAsync(usu.IdUsuarios);

        // profissional de outra empresa também é recusado e nada muda (nem o carimbo)
        var deOutra = await s.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas, outraEmpresa.Ativa.ProfissionalId);
        Assert.False(deOutra.Sucesso);
        await LinhaLivreAsync(usu.IdUsuarios);
        Assert.Equal(antes, await c.Db.Usuarios.AsNoTracking().Where(u => u.IdUsuarios == usu.IdUsuarios).Select(u => u.CarimboSeguranca).SingleAsync());
    }

    /// <summary>MontarIdentidadeAsync: usuário inativo ou inexistente → Resultado.Erro, sem exceção.</summary>
    [Fact]
    public async Task MontarIdentidade_de_usuario_inativo_ou_inexistente_recusa_sem_excecao()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, c.Empresa.IdEmpresas);
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE USUARIOS SET ATIVO = 0 WHERE ID_USUARIOS = {usu.IdUsuarios}");
        var conta = UsuariosTeste.Servico(c.Db, c.Ativa);

        Assert.False((await conta.MontarIdentidadeAsync(usu.IdUsuarios)).Sucesso);
        Assert.False((await conta.MontarIdentidadeAsync(usu.IdUsuarios, c.Empresa.IdEmpresas)).Sucesso);
        Assert.False((await conta.MontarIdentidadeAsync(int.MaxValue, c.Empresa.IdEmpresas)).Sucesso);
    }

    /// <summary>Sessão aberta de usuário inativado: troca de empresa (POST) e tela comum voltam ao login, sem erro 500.</summary>
    [Fact]
    public async Task Usuario_inativado_com_sessao_aberta_nao_troca_de_empresa()
    {
        await using var a = await Cenario.CriarAsync();
        await using var b = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.CriarAsync();
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, a.Empresa.IdEmpresas);
        await UsuariosTeste.VincularAsync(usu.IdUsuarios, b.Empresa.IdEmpresas);
        using var web = app.Cliente();
        await web.EntrarAsync(usu.Login);
        var form = await web.GetAsync("/Conta/Empresa");
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);

        await a.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE USUARIOS SET ATIVO = 0 WHERE ID_USUARIOS = {usu.IdUsuarios}");
        // o formulário já foi aberto antes: o POST chega com o cookie antigo
        var html = await form.Content.ReadAsStringAsync();
        var token = System.Text.RegularExpressions.Regex.Match(html, """name="__RequestVerificationToken" type="hidden" value="([^"]+)""").Groups[1].Value;
        var post = await web.Http.PostAsync("/Conta/Empresa", new FormUrlEncodedContent(
        [
            new("IdEmpresa", a.Empresa.IdEmpresas.ToString()), new("__RequestVerificationToken", WebUtility.HtmlDecode(token)),
        ]));
        Assert.NotEqual(HttpStatusCode.InternalServerError, post.StatusCode);
        Assert.False(post.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(v => v.StartsWith("LabControl.Auth=") && !v.StartsWith("LabControl.Auth=;")),
            "não pode receber cookie de sessão novo");
        var depois = await web.GetAsync("/");
        Assert.StartsWith("https://localhost/Conta/Login", depois.Destino());
        var ultima = await a.Db.Usuarios.AsNoTracking().Where(u => u.IdUsuarios == usu.IdUsuarios).Select(u => u.IdEmpresasUltima).SingleAsync();
        Assert.Null(ultima);
    }

    /// <summary>A recarga da sessão (carimbo mudou) não grava ID_EMPRESAS_ULTIMA (gravarUltima: false).</summary>
    [Fact]
    public async Task Recarga_da_sessao_nao_grava_a_ultima_empresa()
    {
        await using var c = await Cenario.CriarAsync();
        var usu = await UsuariosTeste.ComPermissoesAsync(c, "USUARIOS.CONSULTAR");
        using var web = app.Cliente();
        await web.EntrarAsync(usu.Login);
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync("/Usuarios")).StatusCode);
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE USUARIOS SET ID_EMPRESAS_ULTIMA = NULL WHERE ID_USUARIOS = {usu.IdUsuarios}");
        var p = await PerfilDoUsuarioAsync(c, usu);
        var extra = await IdPermissaoAsync(c.Db, "PRODUTOS.CONSULTAR");
        await c.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO PERFIS_PERMISSOES (ID_PERFIS, ID_PERMISSOES) VALUES ({p}, {extra})");

        var r = await web.GetAsync("/");
        Assert.True(r.Headers.TryGetValues("Set-Cookie", out var novos) && novos.Any(v => v.StartsWith("LabControl.Auth")), "deveria recarregar");
        Assert.Null(await c.Db.Usuarios.AsNoTracking().Where(u => u.IdUsuarios == usu.IdUsuarios).Select(u => u.IdEmpresasUltima).SingleAsync());
    }

    /// <summary>
    /// D-2 (rodada 2): a mensagem da T04 depois de gravar o perfil ainda diz que as permissões valem "a partir da
    /// próxima entrada ou troca de empresa" — desde a D-31 elas valem na request seguinte. Falha hoje.
    /// </summary>
    [Fact]
    public async Task Mensagem_da_T04_ao_gravar_o_perfil_descreve_a_D31()
    {
        await using var c = await Cenario.CriarAsync();
        var adm = await UsuariosTeste.ComPermissoesAsync(c, "PERFIS.CONSULTAR", "PERFIS.ALTERAR");
        var alvo = await NovoPerfilAsync(c, "PRODUTOS.CONSULTAR");
        var nome = await c.Db.Perfis.AsNoTracking().Where(p => p.IdPerfis == alvo).Select(p => p.Nome).SingleAsync();
        using var web = app.Cliente();
        await web.EntrarAsync(adm.Login);

        var post = await web.PostarAsync($"/Perfis/Editar/{alvo}", $"/Perfis/Editar/{alvo}",
            ("Nome", nome), ("Ativo", "true"), ("Permissoes", (await IdPermissaoAsync(c.Db, "PRODUTOS.CONSULTAR")).ToString()));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        var lista = await (await web.GetAsync(post.Destino()!)).HtmlAsync();
        Assert.Contains("Perfil gravado.", lista);
        Assert.DoesNotContain("próxima entrada ou troca de empresa", lista);
    }

    /// <summary>
    /// D-4 (rodada 2): o instalador (recriar.ps1 -Empresa, também -Dev e carregar-legado.ps1) roda o inicial.sql, cujo
    /// "INSERT INTO USUARIOS_EMPRESAS ... SELECT ... FROM USUARIOS U ..." dispara o TG_USUEMP_AI, que atualiza USUARIOS:
    /// MySQL 1442 ("Can't update table 'usuarios' in stored function/trigger because it is already used by statement
    /// which invoked this stored function/trigger"). Não depende do FDB (o MigracaoTests pula sem ele). Falha hoje.
    /// </summary>
    [Fact]
    public async Task Instalador_cria_a_empresa_e_o_administrador_vinculado_ao_profissional()
    {
        var banco = BancoTeste.NomeBanco + "_d4";
        Assert.StartsWith(BancoTeste.Prefixo, banco);
        try
        {
            await BancoTeste.RecriarAsync(banco, "Laboratório Instalado Ltda");
            await using var con = new MySqlConnection(new MySqlConnectionStringBuilder(BancoTeste.ConnectionString) { Database = banco }.ConnectionString);
            await con.OpenAsync();
            await using var cmd = new MySqlCommand("""
                SELECT COUNT(*) FROM USUARIOS U JOIN USUARIOS_EMPRESAS V ON V.ID_USUARIOS = U.ID_USUARIOS
                  JOIN ENTIDADES X ON X.ID_ENTIDADES = V.ID_ENTIDADES_FUNC
                 WHERE U.LOGIN = 'ADMINISTRADOR' AND X.NOME = 'USUÁRIO ESPECIAL DO SISTEMA' AND V.ATIVO = 1
                """, con);
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }
        finally
        {
            // sem banco na conexão: rodando só este teste, o banco principal da execução ainda não existe
            await using var con = new MySqlConnection(new MySqlConnectionStringBuilder(BancoTeste.ConnectionString) { Database = "" }.ConnectionString);
            await con.OpenAsync();
            await using var drop = new MySqlCommand($"DROP DATABASE IF EXISTS `{banco}`", con);
            await drop.ExecuteNonQueryAsync();
        }
    }

    // ------------------------------------------------------------------ apoio

    private static async Task<int> PerfilDoUsuarioAsync(Cenario c, Usuario usu) =>
        await c.Db.UsuariosPerfis.AsNoTracking().Where(up => up.IdUsuarios == usu.IdUsuarios).Select(up => up.IdPerfis).SingleAsync();

    private static async Task<int> IdPermissaoAsync(LabControl.Data.LabDbContext db, string codigo) =>
        await db.Permissoes.AsNoTracking().Where(p => p.Codigo == codigo).Select(p => p.IdPermissoes).SingleAsync();

    private static async Task<int> NovoPerfilAsync(Cenario c, string codigo)
    {
        var perfil = new Perfil { Nome = "P" + Guid.NewGuid().ToString("N")[..10] };
        c.Db.Add(perfil);
        await c.Db.SaveChangesAsync();
        c.Db.Add(new PerfilPermissao { IdPerfis = perfil.IdPerfis, IdPermissoes = await IdPermissaoAsync(c.Db, codigo) });
        await c.Db.SaveChangesAsync();
        return perfil.IdPerfis;
    }

    /// <summary>A linha do usuário não ficou travada por transação esquecida (NOWAIT falharia com 3572).</summary>
    private static async Task LinhaLivreAsync(int idUsuario)
    {
        await using var con = await AbrirAsync();
        await ExecutarAsync(con, $"SELECT ID_USUARIOS FROM USUARIOS WHERE ID_USUARIOS = {idUsuario} FOR UPDATE NOWAIT");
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
