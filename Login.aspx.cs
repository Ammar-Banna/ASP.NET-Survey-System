using System;
using System.Collections.Generic;
using System.Data;
using System.Web.Security;
using System.Web.UI;

namespace survey_project
{
    public partial class Login : Page
    {
        CRUD myCrud = new CRUD();

        protected void Page_Load(object sender, EventArgs e)
        {
            if (User.Identity.IsAuthenticated)
            {
                Response.Redirect("ShowData.aspx", false);
                Context.ApplicationInstance.CompleteRequest();
            }
        }

        protected void btnLogin_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtUser.Text) || string.IsNullOrWhiteSpace(txtPass.Text))
            {
                ShowMessage("Please enter username and password.", "text-warning");
                return;
            }

            try
            {
                string sql = "SELECT UserName FROM Users WHERE UserName=@user AND UserPassword=@pass";
                var para = new Dictionary<string, object>
                {
                    { "@user", txtUser.Text.Trim() },
                    { "@pass", txtPass.Text.Trim() }
                };

                DataTable dt = myCrud.getDTPassSqlDic(sql, para);

                if (dt != null && dt.Rows.Count > 0)
                {
                    FormsAuthentication.SetAuthCookie(txtUser.Text.Trim(), false);
                    Response.Redirect("ShowData.aspx", false);
                    Context.ApplicationInstance.CompleteRequest();
                }
                else
                {
                    ShowMessage("Invalid username or password!", "text-danger");
                }
            }
            catch (Exception ex)
            {
                ShowMessage("Error: " + ex.Message, "text-danger");
            }
        }

        private void ShowMessage(string msg, string cssClass)
        {
            lblMsg.Text = msg;
            lblMsg.CssClass = $"fw-bold small d-block mt-2 {cssClass}";
        }
    }
}