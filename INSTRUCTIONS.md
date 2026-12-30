# Setup and Permission Instructions

These steps configure Microsoft 365 Photo Manager with the recommended security model:

- Operators hold the **People Administrator** role.
- People Administrator is listed as an allowed role in the tenant's **photoUpdateSettings** policy.
- The app signs in with **delegated** permissions only. It has no client secret and no application permissions, so it can never do more than the signed-in operator is allowed to do.

An upload succeeds only when all three layers allow it: app consent, the operator's role, and the photo update policy.

## 1. Register the app

1. Open the [Microsoft Entra admin center](https://entra.microsoft.com) and go to **App registrations > New registration** (or open your existing registration).
2. Set supported account types to **Accounts in this organizational directory only**.
3. Under **Authentication > Add a platform > Mobile and desktop applications**, add the redirect URI `http://localhost` and save. Do not add it as a Web or SPA platform.
4. From **Overview**, copy the **Directory (tenant) ID** and **Application (client) ID** into the app's **Connection** tab.

No client secret or certificate is needed.

Microsoft documentation:

- [Register an application](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app)
- [Desktop app configuration and redirect URIs](https://learn.microsoft.com/en-us/entra/identity-platform/scenario-desktop-app-configuration)

## 2. Add API permissions

Under **API permissions > Add a permission > Microsoft Graph > Delegated permissions**, add:

| Permission | Why the app needs it |
| --- | --- |
| `User.Read` | Confirm the signed-in account. |
| `User.ReadBasic.All` | Search for users and match bulk files by email or UPN. |
| `ProfilePhoto.ReadWrite.All` | Read and replace user photos. |

Then select **Grant admin consent** for your tenant.

Recommended: in **Enterprise applications > your app > Properties**, set **Assignment required** to **Yes**, then assign only your photo operators under **Users and groups**.

Microsoft documentation:

- [Grant tenant-wide admin consent](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/grant-admin-consent)
- [Microsoft Graph permissions reference](https://learn.microsoft.com/en-us/graph/permissions-reference)
- [Update profile photo](https://learn.microsoft.com/en-us/graph/api/profilephoto-update?view=graph-rest-1.0)
- [List users](https://learn.microsoft.com/en-us/graph/api/user-list?view=graph-rest-1.0)

## 3. Assign the People Administrator role

1. In the Entra admin center, go to **Roles and administrators > People Administrator**.
2. Select **Add assignments** and choose each operator.
3. If you use Privileged Identity Management (PIM), make the assignment **eligible**. Operators activate it before signing in to the app.

Microsoft documentation:

- [People Administrator role](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/permissions-reference)
- [Assign Microsoft Entra roles](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/manage-roles-portal)
- [Activate a role with PIM](https://learn.microsoft.com/en-us/entra/id-governance/privileged-identity-management/pim-how-to-activate-role)

## 4. Allow People Administrator in the photo update policy

Having the role is not enough if the tenant's policy does not list it. These steps use [Graph Explorer](https://developer.microsoft.com/graph/graph-explorer). This is a one-time task; the photo app itself does not need any `PeopleSettings` permission.

The signed-in administrator needs a role that can update the policy (People Administrator is the least privileged supported role) and consent to the delegated `PeopleSettings.ReadWrite.All` permission.

**Check the current policy:**

```
GET https://graph.microsoft.com/beta/admin/people/photoUpdateSettings
```

**Update it** (PATCH with this body):

```
PATCH https://graph.microsoft.com/beta/admin/people/photoUpdateSettings

{
  "allowedRoles": [
    "fe930be7-5e62-47db-91af-98c3a49a38b1",
    "62e90394-69f5-4237-9190-012177145e10",
    "024906de-61e5-49c8-8572-40335f1e0e10"
  ]
}
```

| Role | ID |
| --- | --- |
| User Administrator | `fe930be7-5e62-47db-91af-98c3a49a38b1` |
| Global Administrator | `62e90394-69f5-4237-9190-012177145e10` |
| People Administrator | `024906de-61e5-49c8-8572-40335f1e0e10` |

Important:

- PATCH replaces the whole list. Include every role that should keep access, including any others returned by your GET.
- `source` must be `cloud`. If it is `onPremises`, cloud photo updates are disabled.
- This is tenant-wide. When the list is restricted, people without a listed role cannot change photos, including their own.
- Changes can take up to **24 hours** to take effect.
- This is a Microsoft Graph **beta** API and may change.

Microsoft documentation:

- [Manage profile photo settings](https://learn.microsoft.com/en-us/graph/profilephoto-configure-settings)
- [Update photoUpdateSettings](https://learn.microsoft.com/en-us/graph/api/photoupdatesettings-update?view=graph-rest-beta)

## 5. Sign in and use the app

1. Activate People Administrator in PIM, if applicable.
2. On the **Connection** tab, enter the IDs and select **Sign in and check access**.
3. Update one user or a batch. **Back up existing photo** is selected by default. If you clear it, the previous photo is not saved and cannot be recovered by this app. Backup files are named `username_date_time_ID.jpg`.

The access check verifies consent and directory reads. It cannot verify the role or policy; those are enforced on the first upload.

## Troubleshooting

| Error | What to do |
| --- | --- |
| `AADSTS900971` or `AADSTS50011` | Add `http://localhost` under the Mobile and desktop applications platform, and confirm the client ID. |
| Missing delegated permissions | Add all three permissions, grant admin consent, sign out, and sign in again. |
| `ForbiddenByAdminEditPolicy` | Add the operator's role to photoUpdateSettings (section 4) and allow up to 24 hours. |
| Other HTTP 403 | Confirm the role is active, check its administrative-unit scope and the target user's privileges. Keep the request ID for support. |
