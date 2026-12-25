# Code signing policy と申請の準備

現状は未署名です。設定ファイルの署名と、Windows 用のコード署名は独立しています。SignPath への申請・認証情報の設定・署名の開始は行っていません。

## 申請用の情報

| 項目 | 内容 |
|---|---|
| Project name | VRCProjectSetup |
| Project description | Open-source Windows desktop wizard for onboarding collaborators to GitHub-hosted Unity projects. It guides users through Git, SSH, repository access, cloning, optional Git LFS and VRChat Creator Companion, and Unity launch checks. |
| Repository | https://github.com/natane-abura/VRCProjectSetup |
| Public releases | https://github.com/natane-abura/VRCProjectSetup/releases |
| License | MIT |
| Platform | Windows x64, WPF, .NET Framework 4.8 |
| Build | GitHub-hosted Windows runner, .github/workflows/build.yml, Build.ps1 |
| Target | VRCProjectSetup.exe, product VRCProjectSetup, identical file and product versions |
| Committer, reviewer, approver | @natane-abura |

[Privacy and code signing policy](../README.md#code-signing-policy) · [Foundation conditions](https://signpath.org/terms) · [Application](https://signpath.org/apply) · [GitHub integration](https://docs.signpath.io/trusted-build-systems/github)

## 申請前

- 公開版をリリースし、機能、利用手順、変更内容、削除方法、プライバシーを公開します。ビルド手順と CI も審査対象です。
- 責任者が GitHub と SignPath で多要素認証を確認します。役割の変更があれば README を更新します。申請者の連絡先は公開リポジトリに書かず、本人が申請フォームで入力します。
- 定期的な保守、利用実績、変更のレビュー記録を正確に示します。公開直後の承認は保証されません。審査に必要なデータは公開例のみを使います。
- 外部から渡された設定はデータとして扱います。利用者が確認した GitHub プロジェクトを取得し、VCC または Unity Hub で本人が開きます。配布元を確認する必要があり、取得されるコードや非公開のプロジェクトは審査・署名の対象に含めません。

## 採択後

1. SignPath 側で GitHub のビルド元と対象リポジトリを限定します。ビルド成果物は ZIP 内の VRCProjectSetup.exe だけです。ファイル名、製品名、バージョンの一致を必須にし、対象外ファイルの追加は拒否します。
2. リリース担当者と手動承認者、保護されたタグ、署名専用の GitHub Environment を設定します。PR や任意ブランチに鍵を渡さないでください。リリースごとにソースとワークフローを確認します。
3. README とリリースページの **Code signing policy** に次のクレジットを掲載します。承認前は署名されたと表示しません。

   Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org/)

4. 次の例は未接続です。署名用ジョブはリリースタグと承認済み環境に制限し、公式アクションの固定コミットと入力項目を導入時に再確認します。トークンは環境シークレットに保管します。署名対象 ID は同じ実行の unsigned ステップの出力に限定します。

```yaml
- name: Request approved release signature
  if: github.event_name == 'push' && startsWith(github.ref, 'refs/tags/v')
  uses: signpath/github-action-submit-signing-request@f6fab66967157cd0cb21458b70a4dcf0d0c273eb # v3
  with:
    api-token: ${{ secrets.SIGNPATH_API_TOKEN }}
    organization-id: ${{ vars.SIGNPATH_ORGANIZATION_ID }}
    project-slug: ${{ vars.SIGNPATH_PROJECT_SLUG }}
    signing-policy-slug: ${{ vars.SIGNPATH_POLICY_SLUG }}
    github-artifact-id: ${{ steps.unsigned.outputs.artifact-id }}
    wait-for-completion: true
    output-artifact-directory: signed
```

5. 署名済み EXE は別ディレクトリで検査します。Windows SDK の `signtool verify /pa /all /v signed\VRCProjectSetup.exe`、証明書の発行先、タイムスタンプ、製品名、対象バージョンを確認してから SHA-256 を再計算し、新しいリリースに添付します。未署名版のハッシュは再利用できません。署名が有効でも SmartScreen の表示は保証されません。
