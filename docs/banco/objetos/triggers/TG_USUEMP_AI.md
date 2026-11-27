# TG_USUEMP_AI

Vínculo com empresa incluído: soma 1 em `USUARIOS.CARIMBO_SEGURANCA` (D-31). O comando que dispara não pode ler `USUARIOS` (erro 1442).

**Tabela:** [`USUARIOS_EMPRESAS`](../tabelas/USUARIOS_EMPRESAS.md) · **Momento:** AFTER INSERT · **Criticidade:** ⚪ Normal · **Script:** `Scripts/v2/03_triggers.sql`

> Seções técnicas geradas a partir de `Scripts/v2/*.sql` (fonte da verdade). Mudou o script? Rode `node tools/gerador-docs/gerar.mjs` (regras de negócio ficam em `tools/gerador-docs/meta_*.mjs`).

## Substitui no legado
— (o legado lia os direitos a cada tela)

Comentário do script: _Carimbo de segurança (D-31): vínculo com empresa, perfis do usuário, perfil ativado/inativado ou permissões do perfil mudaram → soma 1 em USUARIOS.CARIMBO_SEGURANCA. A aplicação compara com o carimbo do cookie a cada request e recarrega empresa, profissional e permissões da sessão aberta (ou a encerra, se o acesso acabou). ALTERADO_EM fica como estava: não é uma alteração do cadastro do usuário. Vale também na migração (é barato e a sessão de quem migra continua certa). Exclusão em cascata não dispara trigger: USUARIOS_EMPRESAS → USUARIOS_PERFIS é coberta pelo TG_USUEMP_AD e PERFIS → PERFIS_PERMISSOES só apaga perfil sem usuário (FK de USUARIOS_PERFIS)._

## Colunas que a trigger preenche/ajusta
- —

## Validações (mensagens SQLSTATE 45000)
- — (não recusa operações)

## Variáveis de sessão
- —

## O que acessa
- **Altera outras tabelas:** [`USUARIOS`](../tabelas/USUARIOS.md)
- **Lê outras tabelas:** —
- **Chama:** —

## Impacto na aplicação
- —

## Telas e processos relacionados
- **Telas:** [T02 Usuários](../../../telas/T02-usuarios.md) · [T13 Profissionais](../../../telas/T13-profissionais.md) · [T00 Login e seleção de empresa](../../../telas/T00-login-empresa.md)
- **Processos:** [P01 Multiempresa e empresa ativa](../../../processos/P01-multiempresa.md) · [P02 Autenticação, sessão e permissões](../../../processos/P02-autenticacao-permissoes.md)

## Código
```sql
CREATE TRIGGER TG_USUEMP_AI AFTER INSERT ON USUARIOS_EMPRESAS FOR EACH ROW
BEGIN
  UPDATE USUARIOS SET CARIMBO_SEGURANCA = CARIMBO_SEGURANCA + 1, ALTERADO_EM = ALTERADO_EM
   WHERE ID_USUARIOS = NEW.ID_USUARIOS;
END
```
