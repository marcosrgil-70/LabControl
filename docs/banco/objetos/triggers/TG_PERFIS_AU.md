# TG_PERFIS_AU

Perfil ativado/inativado ou de outra empresa: soma 1 no carimbo de todos os usuários do perfil; nome e descrição não (D-31). O comando que dispara não pode ler `USUARIOS` (erro 1442).

**Tabela:** [`PERFIS`](../tabelas/PERFIS.md) · **Momento:** AFTER UPDATE · **Criticidade:** ⚪ Normal · **Script:** `Scripts/v2/03_triggers.sql`

> Seções técnicas geradas a partir de `Scripts/v2/*.sql` (fonte da verdade). Mudou o script? Rode `node tools/gerador-docs/gerar.mjs` (regras de negócio ficam em `tools/gerador-docs/meta_*.mjs`).

## Substitui no legado
— (o legado lia os direitos a cada tela)

Comentário do script: _perfil: só a situação e a empresa mudam as permissões (nome e descrição não)_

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
- **Processos:** [P02 Autenticação, sessão e permissões](../../../processos/P02-autenticacao-permissoes.md) · [P23 Nova empresa e cópia de cadastros](../../../processos/P23-nova-empresa.md)

## Código
```sql
CREATE TRIGGER TG_PERFIS_AU AFTER UPDATE ON PERFIS FOR EACH ROW
BEGIN
  IF NOT (NEW.ATIVO <=> OLD.ATIVO) OR NOT (NEW.ID_EMPRESAS <=> OLD.ID_EMPRESAS) THEN
    UPDATE USUARIOS SET CARIMBO_SEGURANCA = CARIMBO_SEGURANCA + 1, ALTERADO_EM = ALTERADO_EM
     WHERE ID_USUARIOS IN (SELECT ID_USUARIOS FROM USUARIOS_PERFIS WHERE ID_PERFIS = NEW.ID_PERFIS);
  END IF;
END
```
