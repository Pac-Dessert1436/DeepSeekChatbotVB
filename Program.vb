Imports EdgeTTS.DotNet
Imports System.Net.Http
Imports System.Text
Imports System.Text.Json
Imports System.Text.Json.Serialization
Imports System.Text.RegularExpressions
Imports System.IO
Imports YamlDotNet.Serialization
Imports YamlDotNet.Serialization.NamingConventions

Public NotInheritable Class Message
    Public Property Role As String
    Public Property Content As String
End Class

Public NotInheritable Class DeepSeekRequest
    Public Property Model As String
    Public Property Messages As List(Of Message)
    Public Property Temperature As Double
    Public Property MaxTokens As Integer
    Public Property FrequencyPenalty As Double
    Public Property PresencePenalty As Double
End Class

Public NotInheritable Class Choice
    Public Property Message As Message
End Class

Public NotInheritable Class DeepSeekResponse
    Public Property Choices As List(Of Choice)
End Class

Public NotInheritable Class VoiceConfig
    <JsonPropertyName("assistant")> Public Property Assistant As String
    <JsonPropertyName("user")> Public Property User As String
End Class

Public NotInheritable Class ModelParams
    <JsonPropertyName("temperature")> Public Property Temperature As Double
    <JsonPropertyName("max_tokens")> Public Property MaxTokens As Integer
    <JsonPropertyName("frequency_penalty")> Public Property FrequencyPenalty As Double
    <JsonPropertyName("presence_penalty")> Public Property PresencePenalty As Double
End Class

Public NotInheritable Class AppConfig
    <JsonPropertyName("api_key")> Public Property ApiKey As String
    <JsonPropertyName("system_prompt")> Public Property SystemPrompt As List(Of String)
    <JsonPropertyName("voices")> Public Property Voices As VoiceConfig
    <JsonPropertyName("model_params")> Public Property ModelParams As ModelParams
End Class

Public NotInheritable Class ChatLogEntry
    Public Property Index As Integer
    Public Property Timestamp As String
    Public Property UserMessage As String
    Public Property ChatbotResponse As String
End Class

Public Module Program
    Private _config As AppConfig
    Private _currentIndex As Integer = 0

    Private ReadOnly Property Config As AppConfig
        Get
            If _config Is Nothing Then LoadAppConfig()
            Return _config
        End Get
    End Property

    Private Sub LoadAppConfig()
        Dim configPath = Path.Combine(Directory.GetCurrentDirectory(), "deepseekvb-config.json")
        If File.Exists(configPath) Then
            Dim jsonContent = File.ReadAllText(configPath)
            _config = JsonSerializer.Deserialize(Of AppConfig)(jsonContent)
            ApplyConfigFallbacks()
        Else
            _config = CreateDefaultAppConfig()
        End If
    End Sub

    Private Function CreateDefaultAppConfig() As AppConfig
        Return New AppConfig With {
            .ApiKey = String.Empty,
            .SystemPrompt = New List(Of String),
            .Voices = New VoiceConfig With {
                .Assistant = "zh-CN-YunxiNeural",
                .User = "zh-CN-YunyangNeural"
            },
            .ModelParams = New ModelParams With {
                .Temperature = 0.7,
                .MaxTokens = 500,
                .FrequencyPenalty = 0.3,
                .PresencePenalty = 0.3
            }
        }
    End Function

    Private Sub ApplyConfigFallbacks()
        Dim defaultAppConfig = CreateDefaultAppConfig()
        If _config Is Nothing Then
            _config = defaultAppConfig
            Exit Sub
        End If

        If _config.SystemPrompt Is Nothing Then
            _config.SystemPrompt = defaultAppConfig.SystemPrompt
        End If
        If _config.Voices Is Nothing Then
            _config.Voices = defaultAppConfig.Voices
        End If
        If String.IsNullOrWhiteSpace(_config.Voices.Assistant) Then
            _config.Voices.Assistant = defaultAppConfig.Voices.Assistant
        End If
        If String.IsNullOrWhiteSpace(_config.Voices.User) Then
            _config.Voices.User = defaultAppConfig.Voices.User
        End If

        If _config.ModelParams Is Nothing Then
            _config.ModelParams = defaultAppConfig.ModelParams
        End If
    End Sub

    Public ReadOnly Property VoiceName(isUserMessage As Boolean) As String
        Get
            Return If(isUserMessage, Config.Voices.User, Config.Voices.Assistant)
        End Get
    End Property

    Private Const DEEPSEEK_API_URL As String = "https://api.deepseek.com/chat/completions"

    Private ReadOnly Property VoicesFolderPath As String
        Get
            Return Path.Combine(Directory.GetCurrentDirectory(), "deepseekvb-voices")
        End Get
    End Property

    Private ReadOnly Property ChatLogYamlFilePath As String
        Get
            Return Path.Combine(Directory.GetCurrentDirectory(), "deepseekvb-chatlog.yml")
        End Get
    End Property

    Public Async Function GetDeepSeekResponseAsync _
            (userMessage As String, Optional conversationHistory As List(Of Message) = Nothing) _
            As Task(Of String)
        Using httpClient As New HttpClient
            httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {Config.ApiKey}")

            Dim messages As New List(Of Message) From {
                New Message With {
                    .Role = "system",
                    .Content = String.Join(vbCrLf, Config.SystemPrompt)
                }
            }

            If conversationHistory IsNot Nothing Then
                For Each msg As Message In conversationHistory
                    messages.Add(New Message With {.Role = msg.Role, .Content = msg.Content})
                Next msg
            End If
            messages.Add(New Message With {.Role = "user", .Content = userMessage})

            Dim requestBody As New DeepSeekRequest With {
                .Model = "deepseek-v4-flash",
                .Messages = messages,
                .Temperature = Config.ModelParams.Temperature,
                .MaxTokens = Config.ModelParams.MaxTokens,
                .FrequencyPenalty = Config.ModelParams.FrequencyPenalty,
                .PresencePenalty = Config.ModelParams.PresencePenalty
            }

            Dim options As New JsonSerializerOptions With {
                .PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            }
            Dim jsonContent As String = JsonSerializer.Serialize(requestBody, options)
            Dim content As New StringContent(jsonContent, Encoding.UTF8, "application/json")

            Try
                Dim response = Await httpClient.PostAsync(DEEPSEEK_API_URL, content)
                Dim responseContent = Await response.Content.ReadAsStringAsync()

                If response.IsSuccessStatusCode Then
                    Dim jsonResponse =
                        JsonSerializer.Deserialize(Of DeepSeekResponse)(responseContent, options)
                    Return jsonResponse.Choices(0).Message.Content
                Else
                    Return $"API Error: {response.StatusCode} - {responseContent}"
                End If
            Catch ex As Exception
                Return $"Request failed: {ex.Message}"
            End Try
        End Using
    End Function

    Public Sub EnsureVoicesFolderExists()
        If Not Directory.Exists(VoicesFolderPath) Then Directory.CreateDirectory(VoicesFolderPath)
    End Sub

    Public ReadOnly Property NextConversationIndex As Integer
        Get
            _currentIndex += 1
            Return _currentIndex
        End Get
    End Property

    Public Async Function SaveVoiceAsync _
            (textContent As String, isUserMessage As Boolean, index As Integer) As Task
        EnsureVoicesFolderExists()
        Dim prefix As String = If(isUserMessage, "user_input", "bot_output")
        Dim outputFile As String = Path.Combine(VoicesFolderPath, $"{prefix}_{index}.mp3")

        textContent = Regex.Replace(textContent, "([A-G])#", "$1 sharp")

        Const MAX_RETRIES As Integer = 5
        Const RETRY_DELAY As Integer = 1000
        For retryCount As Integer = 0 To MAX_RETRIES - 1
            Try
                Dim tts As New Communicate(textContent, VoiceName(isUserMessage))
                Await tts.SaveAsync(outputFile)
                Exit Function
            Catch ex As Exception
                Console.WriteLine(
                    $"[RETRY {retryCount + 1}/{MAX_RETRIES}] Failed to save voice: {ex.Message}")
            End Try

            If retryCount < MAX_RETRIES - 1 Then
                Await Task.Delay(RETRY_DELAY)
            End If
        Next

        Throw New Exception($"Failed to save voice after {MAX_RETRIES} attempts")
    End Function

    Public Sub SaveChatLog(userMessage As String, botResponse As String, index As Integer)
        EnsureVoicesFolderExists()
        Dim timestamp As String = Date.Now.ToString("yyyy-MM-dd HH:mm:ss")

        Dim entries As New List(Of ChatLogEntry)
        If File.Exists(ChatLogYamlFilePath) Then
            Dim yamlContent As String = File.ReadAllText(ChatLogYamlFilePath)
            Dim deserializer = New DeserializerBuilder() _
                .WithNamingConvention(CamelCaseNamingConvention.Instance) _
                .Build()
            entries = deserializer.Deserialize(Of List(Of ChatLogEntry))(yamlContent)
        End If
        entries.Add(New ChatLogEntry With {
            .Index = index,
            .Timestamp = timestamp,
            .UserMessage = userMessage,
            .ChatbotResponse = botResponse
        })

        Dim serializer =
            New SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
        File.WriteAllText(ChatLogYamlFilePath, serializer.Serialize(entries), Encoding.UTF8)
    End Sub

    Public Async Function MainAsync() As Task
        If String.IsNullOrWhiteSpace(Config.ApiKey) Then
            Console.Write("Enter your DeepSeek API key: ")
            Config.ApiKey = Console.ReadLine().Trim()
            If String.IsNullOrWhiteSpace(Config.ApiKey) Then
                Console.WriteLine("[ERROR] DeepSeek API key is empty. Exiting...")
                Exit Function
            End If
        End If

        Console.ForegroundColor = ConsoleColor.Cyan
        Console.WriteLine("===== DeepSeek Chatbot, Powered by VB.NET =====")
        Console.ResetColor()
        Console.WriteLine("To ensure smooth conversation, please think carefully before pressing Enter.")
        Console.ForegroundColor = ConsoleColor.White
        Console.WriteLine("Empty message input terminates the program.")
        Console.ResetColor()
        Console.WriteLine("The program has no instant voice output from the console.")
        Console.WriteLine("All voice files are saved to the `deepseekvb-voices` folder.")
        Console.WriteLine("Conversation logs are saved to `deepseekvb-chatlog.yml`.")
        Console.WriteLine()

        EnsureVoicesFolderExists()
        Dim conversationHistory As New List(Of Message)
        Do
            Console.Write("YOU: ")
            Dim userInput As String = Console.ReadLine()
            If String.IsNullOrWhiteSpace(userInput) Then
                Console.WriteLine()
                Console.WriteLine("[INFO] Thank you for using the chatbot. Goodbye!")
                Exit Do
            End If
            Console.WriteLine()
            Console.WriteLine("[INFO] Chatbot is thinking...")
            Try
                Dim currentIndex As Integer = NextConversationIndex
                Dim botResponse = GetDeepSeekResponseAsync(userInput, conversationHistory).Result
                Console.WriteLine()
                Console.WriteLine("BOT: " & botResponse)
                conversationHistory.Add(New Message With {
                    .Role = "user",
                    .Content = userInput
                })
                conversationHistory.Add(New Message With {
                    .Role = "assistant",
                    .Content = botResponse
                })
                Console.WriteLine()
                Console.WriteLine("[INFO] Saving voices... ")
                SaveChatLog(userInput, botResponse, currentIndex)
                Try
                    Await SaveVoiceAsync(userInput.Replace("C#", "C sharp"), True, currentIndex)
                    Await SaveVoiceAsync(botResponse.Replace("C#", "C sharp"), False, currentIndex)
                    Console.WriteLine("[INFO] Successfully saved voices and conversation logs.")
                Catch ex As Exception
                    Console.WriteLine($"[WARNING] Failed to save voices: {ex.Message}")
                End Try
            Catch ex As Exception
                Console.WriteLine("[ERROR] " & ex.Message)
            End Try
            Console.WriteLine()
        Loop
    End Function

    Public Sub Main()
        MainAsync().Wait()
    End Sub
End Module