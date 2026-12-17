---
Order: 5
Title: Continuous Integration
Description: Set up GitVersion in a build pipeline.
CardIcon: repeat.svg
---
The [CI integration guide][ci-integration-guide] is the starting point for checkout requirements, provider setup, and passing versions between build steps.

- <span id="github-actions"></span>[GitHub Actions][github-actions].
- <span id="azure-devops"></span>[Azure DevOps][azure-devops].
- <span id="gitlab-ci-pipelines"></span>[GitLab CI][gitlab-ci].
- [All supported integrations][ci-integration-guide].

## Share one version across jobs

From v7.1, run `gitversion calculate` in the job with the Git checkout and pass
its complete JSON to later jobs as a trusted artifact. Run `gitversion output`
where the variables are needed. Each job can choose its own output format
without fetching history again.

See the [two-job example][two-jobs] and [Use version output][use-version-output].

[ci-integration-guide]: /docs/reference/build-servers

[github-actions]: /docs/reference/build-servers/github-actions

[azure-devops]: /docs/reference/build-servers/azure-devops

[gitlab-ci]: /docs/reference/build-servers/gitlab

[use-version-output]: /docs/usage/cli/output

[two-jobs]: /docs/migration/v7.0-to-v7.1#reuse-a-version-across-jobs
