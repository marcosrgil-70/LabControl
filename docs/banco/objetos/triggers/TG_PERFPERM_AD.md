# TG_PERFPERM_AD

Permissão retirada do perfil: soma 1 no carimbo de todos os usuários do perfil (D-31). O comando que dispara não pode ler `USUARIOS` (erro 1442).

**Tabela:** [`PERFIS_PERMISSOES`](../tabelas/PERFIS_PERMISSOES.md) · **Momento:** AFTER DELETE · **Criticidade:** ⚪ Normal · **Script:** `Scripts/v2/03_triggers.sql`

> Seções técnicas geradas a partir de `Scripts/v2/*.sql` (fonte da verdade). Mudou o script? Rode `node tools/gerador-docs/gerar.mjs` (regras de negócio ficam em `tools/gerador-docs/meta_*.mjs`).

## Substitui no legado
— (o legado lia os direitos a cada tela)

## Colunas que a trigger preenche/ajusta
- —

## Validações (mensagens SQLSTATE 45000)
- — (não recusa operações)

## Variáveis de sessão
- —

## O que acessa
- **Altera outras tabelas:** [`USUARIOS`](../tabelas/USUARIOS.md)
- **Lê outras tabelas:** [`USUARIOS_PERFIS`](../tabelas/USUARIOS_PERFIS.md)
- **Chama:** —

## Impacto na aplicação
- —

## Telas e processos relacionados
- **Telas:** [T04 Perfis e permissões](../../../telas/T04-perfis-permissoes.md)
- **Processos:** [P02 Autenticação, sessão e permissões](../../../processos/P02-autenticacao-permissoes.md)

## Código
```sql
CREATE TRIGGER TG_PERFPERM_AD AFTER DELETE ON PERFIS_PERMISSOES FOR EACH ROW
BEGIN
  UPDATE USUARIOS SET CARIMBO_SEGURANCA = CARIMBO_SEGURANCA + 1, ALTERADO_EM = ALTERADO_EM
   WHERE ID_USUARIOS IN (SELECT ID_USUARIOS FROM USUARIOS_PERFIS WHERE ID_PERFIS = OLD.ID_PERFIS);
END
```
