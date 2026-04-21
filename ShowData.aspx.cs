using System;
using System.Collections.Generic;
using System.Data;
using System.Web.UI;
using System.Web.UI.WebControls;

namespace survey_project
{
    public partial class ShowData : Page
    {
        CRUD myCrud = new CRUD();

        protected void Page_Load(object sender, EventArgs e)
        {
            if (!User.Identity.IsAuthenticated) Response.Redirect("Login.aspx");
            if (!IsPostBack) BindData();
        }

        private void BindData(string searchTerm = "")
        {
            string query = "SELECT * FROM v_SurveyResults";
            Dictionary<string, object> para = new Dictionary<string, object>();

            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                query += " WHERE FullName LIKE @search OR Email LIKE @search";
                para.Add("@search", "%" + searchTerm + "%");
            }
            query += " ORDER BY SubmissionDate DESC";

            DataTable dt = myCrud.getDTPassSqlDic(query, para);
            gvResults.DataSource = dt;
            gvResults.DataBind();

            Repeater1.DataSource = dt;
            Repeater1.DataBind();
        }

        protected void btnSearch_Click(object sender, EventArgs e)
        {
            BindData(txtSearch.Text.Trim());
        }

        protected void gvResults_RowEditing(object sender, GridViewEditEventArgs e)
        {
            gvResults.EditIndex = e.NewEditIndex;
            BindData(txtSearch.Text.Trim());
        }

        protected void gvResults_RowCancelingEdit(object sender, GridViewCancelEditEventArgs e)
        {
            gvResults.EditIndex = -1;
            BindData(txtSearch.Text.Trim());
        }

        protected void gvResults_RowUpdating(object sender, GridViewUpdateEventArgs e)
        {
            int responseId = Convert.ToInt32(gvResults.DataKeys[e.RowIndex].Value);
            string newName = ((TextBox)gvResults.Rows[e.RowIndex].FindControl("txtGridName")).Text.Trim();
            string newEmail = ((TextBox)gvResults.Rows[e.RowIndex].FindControl("txtGridEmail")).Text.Trim();

            string sql = "UPDATE SurveyResponses SET FullName=@name, Email=@email WHERE ResponseID=@id";
            var para = new Dictionary<string, object> { { "@name", newName }, { "@email", newEmail }, { "@id", responseId } };

            myCrud.InsertUpdateDelete(sql, para);

            gvResults.EditIndex = -1;
            ShowMessage("Record updated successfully!", "text-success");
            BindData();
        }

        protected void gvResults_RowDeleting(object sender, GridViewDeleteEventArgs e)
        {
            int responseId = Convert.ToInt32(gvResults.DataKeys[e.RowIndex].Value);
            var para = new Dictionary<string, object> { { "@id", responseId } };

            myCrud.InsertUpdateDelete("DELETE FROM ResponseSkills WHERE ResponseID=@id", para);
            myCrud.InsertUpdateDelete("DELETE FROM SurveyResponses WHERE ResponseID=@id", para);

            ShowMessage("Record deleted successfully!", "text-danger");
            BindData();
        }

        protected void btnLogout_Click(object sender, EventArgs e)
        {
            System.Web.Security.FormsAuthentication.SignOut();
            Response.Redirect("Login.aspx");
        }

        protected void btnExportExcel_Click(object sender, EventArgs e)
        {
            gvResults.Columns[gvResults.Columns.Count - 1].Visible = false;

            Response.Clear();
            Response.AddHeader("content-disposition", "attachment;filename=SurveyData.xls");
            Response.ContentType = "application/vnd.ms-excel";
            using (System.IO.StringWriter sw = new System.IO.StringWriter())
            {
                using (HtmlTextWriter hw = new HtmlTextWriter(sw))
                {
                    gvResults.RenderControl(hw);
                    Response.Write(sw.ToString());
                    Response.End();
                }
            }
        }

        public override void VerifyRenderingInServerForm(Control control) { }

        private void ShowMessage(string msg, string css)
        {
            lblAdminMsg.Text = msg;
            lblAdminMsg.CssClass = "fw-bold d-block mb-3 " + css;
        }
    }
}