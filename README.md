# Try Orchard Core

This repository hosts the source for <https://try.orchardcore.net/>, where you can request an Orchard Core demo site.

## Deploying to Azure

The [Build and Deploy to Azure workflow](.github/workflows/deploy.yml) deploys to the production Azure App Service on pushes to `master`. You can also run it manually from the repository's **Actions** tab. A manual run deploys to production too.

The deploy job downloads the publish artifact into its workspace. It deploys `AppOffline` first to take the app offline and release locked files, then deploys the full application. Both steps use `clean: false` to preserve the site's database and media files.

The production deployment uses the `AZURE_WEBAPP_NAME` and `AZURE_WEBAPP_PUBLISH_PROFILE` GitHub Actions secrets. The [Kudu post-deployment hook](PostDeploymentActions/Readme.md) removes `app_offline.htm` after the second deployment. When setting up a new App Service, install the hook separately; the workflow does not install it.

## Putting the site into maintenance mode

In the Azure portal, open the App Service's **Advanced Tools (Kudu)**. Copy `site/wwwroot/AppOffline/app_offline.htm` into `site/wwwroot`. This stops the app and shows the maintenance page. To bring the site back online, delete `site/wwwroot/app_offline.htm`, leaving the copy in `AppOffline` in place.

## Requesting access to Azure or the live site's admin

You don't need direct Azure access to work on the code or to deploy through GitHub Actions. If you need access to the Azure resources or to the live site's Orchard Core admin, [open an issue](https://github.com/OrchardCMS/TryOrchardCore/issues/new) explaining what you need and why. Don't include credentials or publish profiles in the issue.
