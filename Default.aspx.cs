using System;
using System.Collections.Generic;
using System.Configuration;
using System.Net;
using System.Net.Mail;
using System.Web.UI;
using System.Web.UI.WebControls;

namespace survey_project
{
    public partial class _Default : Page
    {
        CRUD myCrud = new CRUD();

        protected void Page_Load(object sender, EventArgs e)
        {
            if (!IsPostBack)
            {
                LoadAllLists();
            }
        }

        private void LoadAllLists()
        {
            myCrud.populateCombo(ddlAge, "SELECT AgeID, AgeRange FROM Ages", "AgeID", "AgeRange");
            ddlAge.Items.Insert(0, new ListItem("-- Select Age Range --", ""));

            myCrud.populateCombo(ddlCountry, "SELECT CountryID, CountryName FROM Countries", "CountryID", "CountryName");
            ddlCountry.Items.Insert(0, new ListItem("-- Select Country --", ""));

            rblGender.DataSource = myCrud.getDT("SELECT GenderID, GenderName FROM Genders");
            rblGender.DataTextField = "GenderName";
            rblGender.DataValueField = "GenderID";
            rblGender.DataBind();

            cblSkills.DataSource = myCrud.getDT("SELECT SkillID, SkillName FROM Skills");
            cblSkills.DataTextField = "SkillName";
            cblSkills.DataValueField = "SkillID";
            cblSkills.DataBind();
        }

        protected void btnSubmit_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtEmail.Text) ||
                string.IsNullOrWhiteSpace(txtName.Text) ||
                string.IsNullOrEmpty(ddlAge.SelectedValue) ||
                rblGender.SelectedIndex == -1 ||
                string.IsNullOrEmpty(ddlCountry.SelectedValue))
            {
                lblMessage.CssClass = "text-danger fw-bold d-block p-3 bg-danger bg-opacity-10 rounded-3 shadow-sm mb-4";
                lblMessage.Text = "<i class='bi bi-exclamation-triangle-fill me-2'></i> Please fill out all required fields.";
                return;
            }

            try
            {
                string queryMain = @"INSERT INTO SurveyResponses (Email, FullName, AgeID, GenderID, CountryID) 
                                     OUTPUT INSERTED.ResponseID 
                                     VALUES (@Email, @FullName, @AgeID, @GenderID, @CountryID)";

                Dictionary<string, object> mainPara = new Dictionary<string, object>
                {
                    { "@Email", txtEmail.Text.Trim() },
                    { "@FullName", txtName.Text.Trim() },
                    { "@AgeID", ddlAge.SelectedValue },
                    { "@GenderID", rblGender.SelectedValue },
                    { "@CountryID", ddlCountry.SelectedValue }
                };

                int newResponseId = myCrud.InsertUpdateDeleteViaSqlDicRtnIdentity(queryMain, mainPara);

                string querySkills = "INSERT INTO ResponseSkills (ResponseID, SkillID) VALUES (@ResponseID, @SkillID)";
                foreach (ListItem item in cblSkills.Items)
                {
                    if (item.Selected)
                    {
                        Dictionary<string, object> skillPara = new Dictionary<string, object>
                        {
                            { "@ResponseID", newResponseId },
                            { "@SkillID", item.Value }
                        };
                        myCrud.InsertUpdateDelete(querySkills, skillPara);
                    }
                }

                pnlSurveyForm.Visible = false;

                Literal ltrSuccess = new Literal();
                ltrSuccess.Text = "<script>document.getElementById('surveyTitle').innerText = 'Submission Successful!'; " +
                                   "document.getElementById('surveyTitle').classList.remove('text-primary'); " +
                                   "document.getElementById('surveyTitle').classList.add('text-success'); " +
                                   "document.querySelector('.card.border-primary').classList.add('submit-success-card');</script>";
                Page.Header.Controls.Add(ltrSuccess);

                lblMessage.CssClass = "text-success fw-bold d-block p-4 bg-success bg-opacity-10 rounded-3 shadow-sm";
                lblMessage.Text = "<i class='bi bi-check-circle-fill me-2'></i> Thank you! Your response has been recorded successfully.";

                SendEmail(txtEmail.Text.Trim(), txtName.Text.Trim());
            }
            catch (Exception ex)
            {
                lblMessage.CssClass = "text-danger fw-bold d-block p-4 bg-danger bg-opacity-10 rounded-3 shadow-sm mb-4";
                lblMessage.Text = "<i class='bi bi-x-circle-fill me-2'></i> An error occurred. Please try again. <br/> <small>" + ex.Message + "</small>";
            }
        }

        protected void btnClear_Click(object sender, EventArgs e)
        {
            ClearForm();
            lblMessage.Text = string.Empty;
            lblMessage.CssClass = string.Empty;
        }

        private void SendEmail(string userEmail, string userName)
        {
            try
            {
                string senderEmail = ConfigurationManager.AppSettings["SmtpEmail"] ?? "surveyasp8@gmail.com";
                string senderPwd = ConfigurationManager.AppSettings["SmtpPassword"] ?? "pvlmpjmkbbkjftdp";

                using (MailMessage mail = new MailMessage())
                {
                    mail.To.Add(userEmail);
                    mail.From = new MailAddress(senderEmail, "Survey System");
                    mail.Subject = "Survey Submission Successful";
                    mail.Body = $"Hi {userName},\n\nThank you for participating in our survey.";

                    using (SmtpClient smtp = new SmtpClient("smtp.gmail.com", 587))
                    {
                        smtp.UseDefaultCredentials = false;
                        smtp.Credentials = new NetworkCredential(senderEmail, senderPwd);
                        smtp.EnableSsl = true;
                        smtp.DeliveryMethod = SmtpDeliveryMethod.Network;
                        smtp.Send(mail);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        private void ClearForm()
        {
            txtEmail.Text = string.Empty;
            txtName.Text = string.Empty;
            ddlAge.SelectedIndex = 0;
            rblGender.SelectedIndex = -1;
            ddlCountry.SelectedIndex = 0;
            cblSkills.ClearSelection();
        }
    }
}