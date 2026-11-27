using LabControl.Data;
using Microsoft.EntityFrameworkCore;

namespace LabControl.Infra;

/// <summary>
/// Ordem fixa das travas ao gravar vínculos e perfis de usuário (D-31): os triggers de <c>USUARIOS_EMPRESAS</c> e
/// <c>USUARIOS_PERFIS</c> atualizam <c>USUARIOS</c> (carimbo de segurança). Quem grava vínculo/perfil trava antes a
/// linha do usuário pela chave, dentro da transação — assim toda gravação vai <c>USUARIOS</c> → vínculo, e a T02
/// (que atualiza o usuário e depois os vínculos) não entra em ciclo com a T13 (que grava só o vínculo).
/// Vários usuários: em ordem crescente de ID.
/// </summary>
public static class TravaUsuarios
{
    public static async Task TravarAsync(LabDbContext db, params int?[] usuarios)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A trava do usuário só vale dentro de uma transação.");
        foreach (var id in usuarios.OfType<int>().Distinct().Order())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT ID_USUARIOS FROM USUARIOS WHERE ID_USUARIOS = {id} FOR UPDATE");
    }
}
