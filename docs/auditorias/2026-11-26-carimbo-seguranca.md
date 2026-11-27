# Auditoria SABOTADOR — Carimbo de segurança da sessão, pendência 10 / D-31 (rodada 1)

## Funcionalidade auditada
Mudanças não commitadas de 26/11/2026:
- coluna `USUARIOS.CARIMBO_SEGURANCA`;
- 10 triggers `TG_USUEMP_AI/AU/AD`, `TG_USUPERF_AI/AU/AD`, `TG_PERFIS_AU` e `TG_PERFPERM_AI/AU/AD`;
- claims `lc:carimbo` e `lc:senha`, `ContaService.ConferirSessaoAsync` e `EstadoSessao`;
- recarga em `Infra/ValidarSessao.cs`;
- regravação do cookie na troca de senha em `ContaController`;
- `gerar.mjs` (a coluna é `calc`);
- passo 16 do roteiro 12 §7.

Regras consideradas:
- permissão, perfil ou vínculo retirados não valem mais na request seguinte;
- senha trocada, usuário inativo, ADMIN_GLOBAL diferente ou acesso à empresa encerrado derrubam a sessão;
- a recarga não troca de empresa nem dá acesso sem vínculo;
- multiempresa;
- `ALTERADO_EM` preservado;
- sem travas novas (D-23/D-30).

## Cenários testados
| # | Cenário (ataque) | Como foi testado | Resultado |
|---|---|---|---|
| 1 | Permissão retirada ou dada, perfil inativado, perfil retirado, profissional trocado, vínculo inativo e senha trocada | `CarimboSegurancaTests` (6) | resistiu |
| 2 | Exclusão em cascata sem trigger: `USUARIOS_EMPRESAS` → `USUARIOS_PERFIS` e `PERFIS` → `PERFIS_PERMISSOES` | leitura de `01_schema.sql:161,170` e dos triggers. O `TG_USUEMP_AD` cobre a 1ª. Na 2ª, o `FK_USUPERF_PERFIS` sem cascata impede apagar perfil com usuário | resistiu |
| 3 | `SP_INICIALIZAR_EMPRESA`, `PR_CRIAR_PERFIL` (`02_funcoes_procedures.sql:345,1250`), cópia de perfil e `INSERT IGNORE ... SELECT` do seed | leitura. São perfis novos sem usuários, ou INSERT de linha, que dispara o trigger | resistiu |
| 4 | Migração T07/M-09 e `LimparInstalacaoAsync` (DELETE com FK desligada) | leitura. DELETE dispara os triggers. Usuário apagado ou reinserido com outro hash leva a Encerrar | resistiu (não executado: ver abaixo) |
| 5 | Catálogo `PERMISSOES` alterado (código renomeado) sem carimbo | leitura. O catálogo só muda com atualização e reinício do app, e `lc:instancia` derruba todos os cookies | resistiu |
| 6 | Corrida entre o carimbo e as permissões em `MontarIdentidadeAsync` | leitura. O carimbo é lido antes, cada comando é um snapshot novo em READ COMMITTED e o trigger soma na mesma transação da mudança: o pior caso é uma recarga a mais | resistiu |
| 7 | Cookie adulterado (sem `lc:carimbo`/`lc:senha`, carimbo "x", carimbo antigo, impressão errada) | `CarimboSegurancaTests.Cookie_sem_as_claims...`. O cookie é cifrado pelo Data Protection | resistiu |
| 8 | Recarga trocando de empresa ou dando acesso sem vínculo; ADMIN_GLOBAL rebaixado | leitura (`ValidarSessao` usa a empresa do cookie e `MontarIdentidadeAsync` confere `EmpresasDoUsuarioAsync`) e `Recarga_sem_acesso_a_empresa_encerra` | resistiu |
| 9 | Cookie novo gravado só na resposta da recarga, sem recarregar na request seguinte | novo `Recarga_regrava_o_cookie_uma_vez` | resistiu |
| 10 | 8 requests AJAX em paralelo com o cookie antigo | novo `Requests_paralelas_durante_a_recarga...` | resistiu |
| 11 | Deadlock: matriz da T04 (`TG_PERFPERM_AI`) × T02 retirando o mesmo perfil do usuário depois de alterar o nome | novo `Matriz_da_T04_em_paralelo_com_T02...` (2 conexões em READ COMMITTED) | resistiu |
| 12 | Deadlock: T13/vínculo (`UPDATE USUARIOS_EMPRESAS` → `TG_USUEMP_AU` → `USUARIOS`) × T02 (`UPDATE USUARIOS` → `UPDATE USUARIOS_EMPRESAS`) | novo `Vinculo_da_T13_em_paralelo_com_T02...` + log do EF da T02 real | falhou (D-1) |
| 13 | Deadlock: T04 inativando o perfil × T02 dando esse perfil a outro usuário; duas T04 em perfis com usuários em comum | leitura das travas: a T04 não precisa da linha de quem ainda não tem o perfil, e as linhas de USUARIOS são travadas na mesma ordem | resistiu (só leitura) |
| 14 | Rehash no login derrubando sessões | hash do `inicial.sql`: V3, HMACSHA512, 100.000 iterações (`01 00000002 000186a0`). M-09 e T02 usam o `GerarHash` atual, então não há rehash | resistiu |
| 15 | Auditoria de USUARIOS e `ALTERADO_EM` | log do EF: `SELECT ALTERADO_EM, CARIMBO_SEGURANCA` relido e a coluna não é enviada. A mudança do trigger não passa pelo EF, então não é auditada. O passo 16 do roteiro confere `ALTERADO_EM` | resistiu |
| 16 | Troca de senha com `Obrigatoria` adulterado no POST | leitura de `ContaController.cs:46-58`: sem empresa, cai na escolha de empresa; não há atalho | resistiu |
| 17 | Documentação e manual | grep | falhou (D-2) |

## Testes executados
- Aprovados: `dotnet test tests/LabControl.Tests --filter "...CarimboSeguranca|ContaFluxo|ContaService|UsuarioService|PerfilService|Multiempresa|AutorizacaoActions|PermissoesMenuPainel|AdministradorDesenvolvimento|AuditoriaTests|EmpresaService|ExigirEmpresa|CadastrosEntidades|RoteiroTests"` → 89/90 (a falha é o teste novo de D-1). Os 3 testes novos de proteção passaram.
- Reprovados: `AuditoriaCarimboSegurancaTests.Vinculo_da_T13_em_paralelo_com_T02_do_mesmo_usuario_nao_da_deadlock` → `T02: Deadlock found when trying to get lock; try restarting transaction`.

## Problemas encontrados

### [MÉDIO] D-1 — Os triggers novos criam um ciclo de travas entre a T02 e a gravação do vínculo (T13 ou outra T02)
- **Onde:**
  - `Scripts/v2/03_triggers.sql`: `TG_USUEMP_AU` (e os demais triggers de `USUARIOS_EMPRESAS`/`USUARIOS_PERFIS`);
  - `Services/VinculoUsuarioProfissionalService.cs:47-48` (`VincularAsync`);
  - `Services/Entidades/ProfissionalService.cs` (vínculo depois de gravar o profissional);
  - `Services/UsuarioService.cs:162-169` (`AlterarAsync`) e `:209-213` (`ExcluirAsync`).
- **Evidência:**
  - O log do EF da `UsuarioService.AlterarAsync` real manda, num lote só e dentro da transação, `UPDATE USUARIOS SET NOME ...` e depois `UPDATE USUARIOS_EMPRESAS SET PADRAO ...`.
  - A gravação do vínculo trava `USUARIOS_EMPRESAS` e, pelo trigger, quer a linha de `USUARIOS`: é a ordem inversa.
  - Antes da D-31 o vínculo não tocava em `USUARIOS` e não havia ciclo.
  - O teste reproduz: `Deadlock found when trying to get lock; try restarting transaction`.
- **Passos para reproduzir:**
  1. Conexão A: `BEGIN; UPDATE USUARIOS SET NOME=... WHERE ID_USUARIOS=U`.
  2. Conexão B: `UPDATE USUARIOS_EMPRESAS SET ... WHERE (U,E)`. Fica esperando a linha U.
  3. Conexão A: `UPDATE USUARIOS_EMPRESAS ... WHERE (U,E)`. Dá 1213.
- **Esperado × obtido:**
  - Esperado: uma gravação espera a outra.
  - Obtido: deadlock. Uma das telas mostra "Tente de novo" (`ErrosMySql`) e nada é gravado.
  - Na aplicação a janela é curta (entre dois comandos do mesmo lote), mas ela também existe entre dois administradores na T02:
    - o local, sem poder editar os dados, começa pelos vínculos;
    - o global começa por `USUARIOS`.
  - Também existe na exclusão de usuário (`ExcluirAsync`) em paralelo com a T13.
- **Correção necessária:** toda gravação em `USUARIOS_EMPRESAS`/`USUARIOS_PERFIS` deve travar antes a linha do usuário (`SELECT 1 FROM USUARIOS WHERE ID_USUARIOS = @u FOR UPDATE`, pela chave, como pede a D-23), na mesma transação. Isso vale para:
  - `VincularAsync`;
  - o vínculo da T13;
  - a T02 (`AlterarAsync` e `ExcluirAsync`, antes do `SaveChanges`);
  - `EmpresaService` e M-09, se forem concorrentes.

  Também é preciso registrar a regra na D-31 e na skill `mudanca-banco`.
- **Teste de regressão:** `tests/LabControl.Tests/AuditoriaCarimboSegurancaTests.cs` › `Vinculo_da_T13_em_paralelo_com_T02_do_mesmo_usuario_nao_da_deadlock` (falha hoje). Atenção: o teste reproduz o ciclo com SQL direto. Depois da correção, ele deve começar a conexão B com o `SELECT ... FOR UPDATE` em `USUARIOS` que o serviço passar a fazer, ou ser trocado por um que chame o serviço.

### [BAIXO] D-2 — Documentação e manual desatualizados
- **Onde:** `docs/telas/T04-perfis-permissoes.md:42` diz "Mudança de perfil vale no próximo login ou troca de empresa (as permissões vão para as claims)."
- **Evidência:**
  - grep no `docs/telas/T04-perfis-permissoes.md`.
  - `docs/manual/manual.html` não diz que a permissão alterada vale na hora, nem que a troca de senha encerra as sessões abertas noutros computadores.
- **Esperado × obtido:**
  - Esperado: a T04 e o manual descrevem a D-31.
  - Obtido: os dois descrevem o comportamento antigo.
- **Correção necessária:**
  - atualizar a T04 (e a T02, na troca e no reset de senha);
  - atualizar o manual, na seção de perfis/usuários e na de troca de senha.
- **Teste de regressão:** não se aplica.

## Pontos não verificados
- M-09/T07 com o legado (`MigracaoTests`, cerca de 10 min, lê o FDB 9.1): os triggers disparam na migração, mas o tempo e as contagens não foram conferidos. Recomendo rodar `MigracaoTests` antes do commit.
- Suíte inteira (343 testes, cerca de 5 min) e testes do navegador: não rodados. Rodei só as áreas afetadas.
- Profissional inativado por uma tela que não seja a T13, sem limpar o vínculo: a claim `lc:profissional` continuaria apontando para ele. Esse comportamento já existia antes; não procurei outro caminho de inativação.
- Usuário excluído entre o `ConferirSessaoAsync` e o `MontarIdentidadeAsync`: o `SingleAsync` lançaria exceção e daria erro 500 nessa request, em vez de encerrar a sessão. A corrida é de milissegundos e não foi provada.
- Espera de trava (1205) no `UPDATE USUARIOS SET ID_EMPRESAS_ULTIMA` da recarga, com uma gravação longa da T04 aberta: daria erro 500 no `ValidatePrincipal`. Não foi provado; as transações da T04 são curtas.

## Arquivos criados pelo auditor
- `tests/LabControl.Tests/AuditoriaCarimboSegurancaTests.cs` (4 testes: 1 falha hoje, D-1; 3 de proteção passam).
- `docs/auditorias/2026-11-26-carimbo-seguranca.md` (este relatório).

## Resultado final
**APROVADO COM RESSALVAS** — não há CRÍTICO nem ALTO. Ficam abertos o MÉDIO D-1 (deadlock novo entre a T02 e a gravação do vínculo) e o BAIXO D-2 (documentação). A migração e a suíte inteira não foram executadas.

---

# Auditoria SABOTADOR — Carimbo de segurança da sessão, pendência 10 / D-31 (rodada 2)

## Funcionalidade auditada
Correções feitas depois da rodada 1 (mudanças não commitadas de 26/11/2026):
- D-1: `Infra/TravaUsuarios.cs` (`SELECT ... FOR UPDATE` em `USUARIOS` pela chave, IDs distintos em ordem crescente, exige transação). É chamado em:
  - `VinculoUsuarioProfissionalService.VincularAsync`, que abre a transação própria quando não há;
  - `ProfissionalService`, para o usuário antigo e o novo;
  - `UsuarioService.AlterarAsync` e `ExcluirAsync`;
  - `EmpresaService.CriarAsync`, para o criador.
- `MontarIdentidadeAsync`:
  - devolve `Resultado.Erro` para usuário inexistente ou inativo;
  - ganhou o parâmetro `gravarUltima`, false na recarga do `ValidarSessao`.
- D-2: T04, T02, manual, D-31 no doc 11 e regra nova na skill `mudanca-banco`.

Regras consideradas:
- as da rodada 1;
- a trava nova não pode criar outro ciclo;
- a transação própria do `VincularAsync` é desfeita quando a validação recusa.

## Cenários testados
| # | Cenário (ataque) | Como foi testado | Resultado |
|---|---|---|---|
| 1 | D-1: T13 (serviço real) × T02 no mesmo usuário | `AuditoriaCarimboSegurancaTests.Vinculo_da_T13_em_paralelo_com_T02...` | resistiu (corrigido) |
| 2 | D-1 nos outros caminhos: `AlterarAsync`, `ExcluirAsync`, `ProfissionalService`, `EmpresaService` e todo `INSERT/UPDATE/DELETE` em `USUARIOS_EMPRESAS`/`USUARIOS_PERFIS` | grep em `Services`, `Controllers` e `Scripts/v2`. As procedures não gravam nessas tabelas; M-09 e `inicial.sql` não são concorrentes | resistiu |
| 3 | Ciclo novo: a T02 trava o usuário e retira o perfil P; a T04 real inativa P e muda a matriz; a T02 depois dá outro perfil e muda o vínculo | novo `T04_real_inativando_o_perfil_em_paralelo_com_T02...` (confere que a T04 ficou esperando) | resistiu |
| 4 | Ordem inversa: a T04 já travou P e o usuário (pelos triggers); a T02 real (`UsuarioService.AlterarAsync`) troca o perfil | novo `T02_real_em_paralelo_com_T04_que_ja_travou_o_perfil...` | resistiu |
| 5 | A T02 dá P a quem não tem (trava compartilhada em `PERFIS` pela FK); a T04 real inativa P (quer a trava exclusiva) | novo `T02_dando_o_perfil_em_paralelo_com_T04_real...`. O carimbo do usuário novo também muda | resistiu |
| 6 | Gravações com vários usuários: T13 trocando o usuário do profissional × T04 num perfil com os dois usuários | leitura. `TravaUsuarios` ordena por ID. O trigger percorre `USUARIOS_PERFIS` pelo índice de `ID_PERFIS`, que tem a chave primária anexada e começa por `ID_USUARIOS`: também em ordem crescente | resistiu (só leitura) |
| 7 | `VincularAsync` fora de transação: grava, confirma e não deixa transação aberta | novo `VincularAsync_sem_transacao_grava...`: outra conexão vê o valor e consegue `FOR UPDATE NOWAIT` na linha | resistiu |
| 8 | `VincularAsync` recusado com a transação própria aberta (profissional inexistente, profissional de outra empresa, usuário sem acesso): desfaz, solta a trava e não muda o carimbo | novo `VincularAsync_recusado_desfaz_a_transacao_e_solta_a_trava` | resistiu |
| 9 | `ProfissionalService` com o 2º `VincularAsync` recusado depois do 1º | leitura. O `return` sem `CommitAsync` descarta a transação de fora. O `VincularAsync` não abre a própria quando já existe uma | resistiu (só leitura) |
| 10 | `MontarIdentidadeAsync` de usuário inativo ou inexistente | novo `MontarIdentidade_de_usuario_inativo_ou_inexistente...` | resistiu |
| 11 | Usuário inativado com o formulário de troca de empresa aberto: POST com o cookie antigo | novo `Usuario_inativado_com_sessao_aberta_nao_troca_de_empresa`: sem erro 500, sem cookie novo, volta ao login e não grava `ID_EMPRESAS_ULTIMA` | resistiu |
| 12 | Recarga gravando `ID_EMPRESAS_ULTIMA` | novo `Recarga_da_sessao_nao_grava_a_ultima_empresa` | resistiu |
| 13 | D-2: documentação, manual e textos das telas | grep de `próxima entrada` e `SessaoValidaAsync` em `docs`, `Controllers`, `Views` e `Services`; teste HTTP da mensagem da T04 | falhou (D-3) |
| 14 | Triggers novos × SQL que grava vínculo lendo `USUARIOS` no mesmo comando (erro 1442 do MySQL) | suíte inteira (`MigracaoTests`); grep de `USUARIOS_EMPRESAS`/`USUARIOS_PERFIS`/`PERFIS_PERMISSOES` em `Scripts/v2`, `Services`, `Infra`, `Controllers`; novo teste do instalador | falhou (D-4) |

## Testes executados
- Aprovados:
  - `dotnet test tests/LabControl.Tests --filter "FullyQualifiedName~AuditoriaCarimboSeguranca"` → 12/13 (a falha é o teste de D-3);
  - filtro das áreas afetadas (`CarimboSeguranca|ContaFluxo|ContaService|UsuarioService|PerfilService|Multiempresa|AutorizacaoActions|PermissoesMenuPainel|AdministradorDesenvolvimento|AuditoriaTests|EmpresaService|ExigirEmpresa|CadastrosEntidades|RoteiroTests|ConcorrenciaTests`) → 104/105;
  - suíte inteira `dotnet test tests/LabControl.Tests` → 359/362 (4 min 3 s). As 3 falhas estão abaixo.
- Reprovados:
  - `MigracaoTests.Instalacao_nova_migra_no_proprio_banco_e_falha_desfaz_tudo` → `ERRO: inicial.sql: mysql (código 1): ERROR 1442 (HY000) at line 35: Can't update table 'usuarios' in stored function/trigger because it is already used by statement which invoked this stored function/trigger.` (D-4; repetido sozinho, mesma falha);
  - novo `AuditoriaCarimboSegurancaRodada2Tests.Instalador_cria_a_empresa_e_o_administrador_vinculado_ao_profissional` → mesma linha 1442 (D-4, não depende do FDB);
  - `AuditoriaCarimboSegurancaRodada2Tests.Mensagem_da_T04_ao_gravar_o_perfil_descreve_a_D31` → `Assert.DoesNotContain() Failure: Sub-string found ... "s valem a partir da próxima entrada ou tr"` (D-3);
  - `AuditoriaConsultaTests.Empresa_ativa_logins_dos_seus_usuarios_e_admin_global_ve_tudo` falhou na suíte inteira (último `Assert.Contains`, auditoria de propostas de outra empresa). Repetido sozinho, passou (2/2). Parece intermitente e sem relação com a D-31: ver "Pontos não verificados".

## Problemas encontrados

### D-1 (rodada 1) — corrigido
O teste da rodada 1 passa com o serviço real. Os três cenários novos com a T04 (itens 3 a 5) não deram deadlock.

### [ALTO] D-4 — O instalador não cria mais o banco: o `inicial.sql` dá erro 1442 com o `TG_USUEMP_AI`
Este defeito já existia na rodada 1 e não foi encontrado nela, porque a suíte inteira e o `MigracaoTests` não foram executados.
- **Onde:**
  - `Scripts/v2/inicial.sql:34-38`: `INSERT INTO USUARIOS_EMPRESAS (...) SELECT U.ID_USUARIOS, ... FROM USUARIOS U JOIN ENTIDADES X ... ON DUPLICATE KEY UPDATE ...`;
  - `Scripts/v2/03_triggers.sql`: `TG_USUEMP_AI` (e `TG_USUEMP_AU`, no caminho do `ON DUPLICATE KEY UPDATE`) faz `UPDATE USUARIOS`.
  - O MySQL não deixa o trigger alterar uma tabela que o comando que o disparou está lendo.
- **Evidência:**
  - `recriar.ps1 -Empresa` (chamado por `BancoTeste.RecriarAsync`) → `ERROR 1442 (HY000) at line 35: Can't update table 'usuarios' in stored function/trigger because it is already used by statement which invoked this stored function/trigger.`;
  - reproduzido no `MigracaoTests.Instalacao_nova_migra_no_proprio_banco_e_falha_desfaz_tudo` (na suíte inteira e sozinho) e no teste novo, que não depende do FDB.
- **Passos para reproduzir:**
  1. Num banco temporário `lc_teste_*`, rodar `.\Scripts\v2\recriar.ps1 -Banco <lc_teste_x> -Empresa "X"`, como faz o `BancoTeste.RecriarAsync`.
  2. Os scripts 01 a 06 passam e o `inicial.sql` para com o 1442.
- **Esperado × obtido:**
  - Esperado: banco criado com a empresa 001 e o ADMINISTRADOR / `Admin123` vinculado ao profissional "USUÁRIO ESPECIAL DO SISTEMA".
  - Obtido: `recriar.ps1` sai com código 1 e o banco fica sem o vínculo do ADMINISTRADOR.
  - Isso afeta:
    - o **instalador** (`-Empresa`);
    - `recriar.ps1 -Dev`;
    - o acerto de um banco de desenvolvimento existente pelo bloco final do `inicial.sql` (CLAUDE.md);
    - `carregar-legado.ps1`. Ele **apaga o `LabControlDB`** e depois para nesse passo, sem migrar: o banco de trabalho seria perdido até a correção. O auditor não rodou esse script.
- **Correção necessária:** o comando que grava em `USUARIOS_EMPRESAS` não pode ler `USUARIOS` no mesmo comando. Por exemplo:
  - ler antes o ID do ADMINISTRADOR numa variável (`SET @adm = (SELECT ID_USUARIOS FROM USUARIOS WHERE LOGIN = 'ADMINISTRADOR')`) e usar `@adm` no `INSERT ... SELECT ... FROM ENTIDADES X`;
  - registrar a restrição na D-31, no MD do `TG_USUEMP_AI`/`AU` e na skill `mudanca-banco`: com esses triggers, nenhum `INSERT/UPDATE/DELETE` em `USUARIOS_EMPRESAS`, `USUARIOS_PERFIS`, `PERFIS` ou `PERFIS_PERMISSOES` pode ter `USUARIOS` no `SELECT`/`JOIN`/subconsulta;
  - rodar a suíte inteira, com o `MigracaoTests`, antes de concluir.
- **Teste de regressão:**
  - `tests/LabControl.Tests/AuditoriaCarimboSegurancaRodada2Tests.cs` › `Instalador_cria_a_empresa_e_o_administrador_vinculado_ao_profissional` (falha hoje);
  - `MigracaoTests` › `Instalacao_nova_migra_no_proprio_banco_e_falha_desfaz_tudo` (falha hoje).

### [BAIXO] D-3 — D-2 corrigido em parte: a tela da T04 e dois documentos ainda descrevem o comportamento antigo
- **Onde:**
  - `Controllers/PerfisController.cs:35`: a mensagem mostrada ao gravar o perfil diz "Perfil gravado. As permissões valem a partir da próxima entrada ou troca de empresa de cada usuário.";
  - `docs/telas/T04-perfis-permissoes.md:61`: "Mudança de perfil vale na próxima entrada ou troca de empresa (aviso ao gravar)." Isso contradiz a linha 42, já corrigida;
  - `docs/processos/P02-autenticacao-permissoes.md:48`: "mudança de perfil vale a partir da próxima entrada ou troca de empresa";
  - `docs/processos/P02-autenticacao-permissoes.md:39`: cita `SessaoValidaAsync`, que não existe mais (agora é `ConferirSessaoAsync`);
  - `docs/processos/P02-autenticacao-permissoes.md:44`: a lista de claims não tem `lc:carimbo` nem `lc:senha`.
- **Evidência:** grep e o teste HTTP abaixo, que falha hoje com a mensagem antiga na lista de perfis.
- **Passos para reproduzir:**
  1. Entrar com um usuário que tenha `PERFIS.ALTERAR`.
  2. Gravar um perfil na T04.
  3. Ler o aviso verde.
- **Esperado × obtido:**
  - Esperado: um aviso de que a mudança vale na hora para quem está no sistema, como o manual já diz.
  - Obtido: o aviso antigo. Ele leva o administrador a pedir aos usuários que saiam e entrem de novo sem necessidade.
- **Correção necessária:**
  - trocar o texto da mensagem em `PerfisController.cs:35`;
  - corrigir T04:61 e P02:39, :44 e :48;
  - se o manual mostrar a imagem desse aviso, refazer as imagens.
- **Teste de regressão:** `tests/LabControl.Tests/AuditoriaCarimboSegurancaRodada2Tests.cs` › `Mensagem_da_T04_ao_gravar_o_perfil_descreve_a_D31` (falha hoje).

## Pontos não verificados
- `ContaController.cs` usa `MontarIdentidadeAsync(...).Valor` sem conferir `Sucesso` em três pontos: `:28` (login), `:58` (troca obrigatória de senha) e `:106` (empresa única).
  - O método agora recusa usuário inativo. Se o usuário for inativado entre o `EntrarAsync` (ou o `ValidarSessao`) e essa chamada, o `Valor` nulo dá erro 500 em vez da mensagem.
  - A janela é de milissegundos e não foi reproduzida.
  - No `:106` o caminho já existia antes (empresa inativada no meio).
- Ciclo que já existia antes da D-31, sem `USUARIOS` no meio. Não foi provado e não é regressão das correções.
  - A T13 grava o profissional X (trava em `ENTIDADES`/`ENTIDADES_FUNCIONARIOS`) e só depois o vínculo.
  - A T02 grava o vínculo com o profissional X: a FK `FK_USUEMP_FUNC` pede trava compartilhada em X.
  - O ciclo precisa de dois administradores ligando o mesmo profissional ao mesmo tempo.
- Os outros `MigracaoTests` passaram na suíte inteira: a M-09, migrando para um banco separado, convive com os triggers. A migração no próprio banco do instalador não pôde ser conferida por causa de D-4.
- `AuditoriaConsultaTests.Empresa_ativa_logins_dos_seus_usuarios_e_admin_global_ve_tudo`: falhou uma vez na suíte inteira e passou sozinho. A asserção que falhou é a da auditoria de propostas com "todas as empresas" e não passa por usuários nem perfis. Não investiguei a causa da intermitência.
- `carregar-legado.ps1` não foi executado: ele apaga o `LabControlDB`. A consequência descrita em D-4 vem da leitura do script e do `BancoTeste.RecriarAsync`.
- Os cenários de concorrência usam SQL direto num dos lados, porque o serviço não pode ser pausado no meio. O SQL segue a ordem que os serviços mandam: primeiro a trava do usuário, depois o lote do EF.

## Arquivos criados pelo auditor
- `tests/LabControl.Tests/AuditoriaCarimboSegurancaRodada2Tests.cs`: 10 testes. 2 falham hoje (D-3 e D-4); os 8 de proteção passam. O teste do instalador cria e apaga o banco temporário `lc_teste_..._d4`.
- Esta seção do relatório.

## Resultado final
**REPROVADO** — D-1 está corrigido e as travas novas não criaram ciclo com a T04, mas o ALTO D-4 está aberto: os triggers da D-31 quebram o `inicial.sql` (erro 1442), e o instalador, o `recriar.ps1 -Dev` e o `carregar-legado.ps1` deixam de funcionar. Também fica aberto o BAIXO D-3 (aviso da T04 e documentos ainda dizem "próxima entrada").

---

# Auditoria SABOTADOR — Carimbo de segurança da sessão, pendência 10 / D-31 (rodada 3)

## Funcionalidade auditada
Correções da rodada 2 (mudanças não commitadas de 26/11/2026):
- D-4: `Scripts/v2/inicial.sql:36-41` lê o ID do ADMINISTRADOR antes, em `@LC_ADM`, e o `INSERT INTO USUARIOS_EMPRESAS ... SELECT` lê só `ENTIDADES`. A restrição do erro 1442 foi registrada na D-31 (`docs/banco/11-MODELO-MYSQL.md`), nos MDs dos 10 triggers (`tools/gerador-docs/meta_outros.mjs`), nos MDs das 4 tabelas e na skill `mudanca-banco`.
- D-3: aviso do `Controllers/PerfisController.cs:35`, `docs/telas/T04-perfis-permissoes.md:61` e `docs/processos/P02-autenticacao-permissoes.md` (:39, :44, :48).
- Intermitência `Duplicate entry 'TB1' for key UQ_EMPRESAS_COD`: `BancoTeste.CodigoAleatorio` e `EmpresaServiceTests.CodigoAsync` não sorteiam mais código começando com "T".

## Cenários testados
| # | Cenário (ataque) | Como foi testado | Resultado |
|---|---|---|---|
| 1 | D-4: instalador (`recriar.ps1 -Empresa`) cria a empresa 001 e o ADMINISTRADOR vinculado ao profissional especial | `AuditoriaCarimboSegurancaRodada2Tests.Instalador_cria_a_empresa_e_o_administrador_vinculado_ao_profissional`, sozinho e no filtro | resistiu (corrigido) |
| 2 | D-4: migração da T07 no próprio banco recém-instalado (apaga o conteúdo inicial tabela a tabela com os triggers ativos) | `MigracaoTests.Instalacao_nova_migra_no_proprio_banco_e_falha_desfaz_tudo` | resistiu |
| 3 | Outro comando que grava em `USUARIOS_EMPRESAS`/`USUARIOS_PERFIS`/`PERFIS`/`PERFIS_PERMISSOES` lendo `USUARIOS` no mesmo comando (1442) | grep em `Scripts/v2` (01 a 06, `inicial.sql`, roteiro, `atualizar.ps1`), `Services` (inclusive `Migracao`), `Infra`, `Controllers`, `instalador/scripts`. `PR_CRIAR_PERFIL` e `SP_INICIALIZAR_EMPRESA` leem só `PERMISSOES`; `MigracaoService:202` faz `DELETE FROM` de uma tabela por comando; o resto é EF (um comando por linha) ou o roteiro com valores em variáveis. Não há trigger em `USUARIOS` que grave nas 4 tabelas | resistiu |
| 4 | `inicial.sql` sem o ADMINISTRADOR (`@LC_ADM` nulo) ou com o vínculo já existente (`ON DUPLICATE KEY UPDATE` → `TG_USUEMP_AU`) | leitura: `@LC_ADM IS NOT NULL` evita linha com usuário nulo; o `AU` não lê `USUARIOS` no comando de origem | resistiu (só leitura) |
| 5 | D-3: aviso da T04 e documentos | `Mensagem_da_T04_ao_gravar_o_perfil_descreve_a_D31` (HTTP); grep de `próxima entrada` e `SessaoValidaAsync` em `docs`, `Controllers`, `Views`, `Services`, `Infra` (sobram só o Diário e a tabela da 1.7 da F1, que são histórico) | resistiu (corrigido) |
| 6 | Restrição 1442 registrada | grep de `1442`: doc 11 (D-31), skill `mudanca-banco`, 10 MDs de triggers, 4 MDs de tabelas, `meta_outros.mjs` | resistiu |
| 7 | Intermitência do `UQ_EMPRESAS_COD`: resta código fixo que o sorteio possa pegar? | grep de `CodEmpresa`/`COD_EMPRESA` em `tests`. Fixos: `TA1`, `TB1` (Multiempresa), `T99` (Gravacao) — todos com "T"; `T01`/`T02` só no roteiro, em banco próprio; `001` do `inicial.sql` existe antes dos testes e o `CriarEmpresaAsync` tenta de novo na duplicata; Navegador usa `Z??` e `CenarioManual` usa `00N`, ambos conferindo antes de gravar | resistiu (ver "Pontos não verificados") |
| 8 | Regressões nas áreas tocadas | filtro `AuditoriaCarimbo|CarimboSeguranca|Multiempresa|EmpresaService|GravacaoTests|ContaFluxo|AdministradorDesenvolvimento|RoteiroTests|Instalacao_nova` | resistiu |

## Testes executados
- Aprovados:
  - `dotnet test tests/LabControl.Tests --filter "FullyQualifiedName~AuditoriaCarimbo|FullyQualifiedName~CarimboSeguranca|FullyQualifiedName~Multiempresa|FullyQualifiedName~EmpresaService|FullyQualifiedName~GravacaoTests|FullyQualifiedName~ContaFluxo|FullyQualifiedName~AdministradorDesenvolvimento|FullyQualifiedName~RoteiroTests|FullyQualifiedName~Instalacao_nova"` → 50/50 (3 min 1 s);
  - `MigracaoTests.Instalacao_nova_migra_no_proprio_banco_e_falha_desfaz_tudo` e `Mensagem_da_T04_ao_gravar_o_perfil_descreve_a_D31`, com nomes → aprovados;
  - `Instalador_cria_a_empresa_e_o_administrador_vinculado_ao_profissional` sozinho, depois do ajuste do teste abaixo → aprovado (20 s).
- Reprovados: nenhum do código de produção.
  - O teste do auditor `Instalador_cria_a_empresa...` falhava **rodando sozinho** com `MySqlException : Unknown database 'lc_teste_20261126224912_41d9'`: o `finally` conectava no banco principal da execução, que só é criado quando outro teste o usa. Corrigido no teste (conexão sem banco). Os dois bancos `_d4` que ficaram dessas execuções e o banco principal da execução filtrada foram apagados (só `lc_teste_*`).
- A suíte inteira não foi repetida: o agente principal informou 363/363 depois das correções e as mudanças desta rodada são o `inicial.sql`, textos e os geradores de código dos testes.

## Problemas encontrados
### D-4 (rodada 2) — corrigido
O instalador e a migração no próprio banco passam. Nenhum outro comando grava nas 4 tabelas lendo `USUARIOS`.

### D-3 (rodada 2) — corrigido
Aviso da T04, T04:61 e P02 (:39, :44, :48) descrevem a D-31.

Nenhum defeito novo.

## Pontos não verificados
- Fora do escopo, já existia antes desta tarefa: `docs/processos/P02-autenticacao-permissoes.md`, linha "ADMINISTRADOR inicial" da tabela, termina com "Nunca em produção: lá os usuários vêm da migração (M-09) com a senha provisória". Isso contradiz a decisão de 29/10/2026 do CLAUDE.md (na instalação nova o ADMINISTRADOR fica com `Admin123`). Vale corrigir o texto quando mexer no P02.
- Intermitência residual muito improvável: `EmpresaServiceTests.CodigoAsync` e o teste do Navegador (`Z??`) conferem o código e só depois gravam; um `CriarEmpresaAsync` em paralelo pode sortear o mesmo código nesse intervalo (1 em 45.360 por sorteio). Não reproduzido.
- Os itens da rodada 2 continuam valendo: `ContaController` usa `MontarIdentidadeAsync(...).Valor` sem conferir `Sucesso` (janela de milissegundos); o ciclo T13 × T02 no mesmo profissional, anterior à D-31.
- `carregar-legado.ps1` e `recriar.ps1 -Dev` não foram executados (apagam o `LabControlDB`). Eles rodam o mesmo `inicial.sql` que o teste do instalador conferiu.

## Arquivos criados pelo auditor
- `tests/LabControl.Tests/AuditoriaCarimboSegurancaRodada2Tests.cs`: o `finally` do `Instalador_cria_a_empresa_e_o_administrador_vinculado_ao_profissional` agora conecta sem banco.
- Esta seção do relatório.

## Resultado final
**APROVADO COM RESSALVAS** — D-3 e D-4 corrigidos com evidência e nenhum defeito CRÍTICO, ALTO ou MÉDIO aberto. As ressalvas são os pontos não verificados acima: o texto antigo do P02, que já existia antes, e as janelas de corrida pequenas, que não foram reproduzidas.
