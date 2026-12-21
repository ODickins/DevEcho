using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DevEcho.Server.Processing.Xml;
using Scriban.Runtime;
using static DevEcho.Tests.TestHelpers;

namespace DevEcho.Tests;

/// <summary>XML and SOAP across the board: request.xml / request.soap, the xml and soap helpers, XML conditions and XSD checks.</summary>
public sealed class XmlSupportTests : IDisposable
{
    private const string Envelope11 = """
        <?xml version="1.0" encoding="utf-8"?>
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/" xmlns:o="urn:orders">
          <soap:Header><o:Auth><o:Token>abc</o:Token></o:Auth></soap:Header>
          <soap:Body>
            <o:GetOrder>
              <o:Id>42</o:Id>
              <o:Line sku="A1">Tea</o:Line>
              <o:Line sku="B2">Cake</o:Line>
            </o:GetOrder>
          </soap:Body>
        </soap:Envelope>
        """;

    private readonly DevEchoFactory _factory = new();
    private readonly HttpClient _client;

    public XmlSupportTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private Task<HttpResponseMessage> PostXml(string path, string xml, string contentType = "text/xml", string? action = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(xml, Encoding.UTF8, contentType) };
        if (action is not null)
        {
            message.Headers.Add("SOAPAction", $"\"{action}\"");
        }

        return _client.SendAsync(message, TestContext.Current.CancellationToken);
    }

    private static async Task<string> Text(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public void Xml_becomes_an_object_without_namespaces()
    {
        var value = XmlTools.ToObject(XmlTools.Parse(Envelope11))!;
        var envelope = Assert.IsType<ScriptObject>(value["Envelope"]);
        var body = Assert.IsType<ScriptObject>(envelope["Body"]);
        var order = Assert.IsType<ScriptObject>(body["GetOrder"]);
        Assert.Equal("42", order["Id"]);
        var lines = Assert.IsType<ScriptArray>(order["Line"]);
        Assert.Equal(2, lines.Count);
        Assert.Equal("A1", ((ScriptObject)lines[0]!)["@sku"]);
        Assert.Equal("Tea", ((ScriptObject)lines[0]!)["#text"]);
    }

    [Fact]
    public void To_xml_round_trips_attributes_text_and_lists()
    {
        var value = XmlTools.ToObject(XmlTools.Parse("<Order id=\"7\"><Line>a</Line><Line>b</Line><Note>x &amp; y</Note></Order>"));
        var xml = XmlTools.ToXml(value, indent: false);
        Assert.Equal("<Order id=\"7\"><Line>a</Line><Line>b</Line><Note>x &amp; y</Note></Order>", xml);
        Assert.Equal("<root><item>1</item><item>2</item></root>", XmlTools.ToXml(new ScriptArray { 1, 2 }, indent: false));
        Assert.Equal("<bad_x0020_name>1</bad_x0020_name>", XmlTools.ToXml(new ScriptObject { ["bad name"] = 1 }, indent: false));
    }

    [Fact]
    public void Dtds_and_entities_are_refused()
    {
        const string bomb = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY a "aaaa">]><x>&a;</x>""";
        Assert.Null(XmlTools.TryParse(bomb));
        Assert.NotNull(XmlTools.Problem(bomb));
    }

    [Fact]
    public void Escape_and_cdata_are_safe()
    {
        Assert.Equal("a &lt;b&gt; &amp; &quot;c&quot; &apos;d&apos;", XmlTools.Escape("a <b> & \"c\" 'd'"));
        Assert.Equal("<![CDATA[x]]]]><![CDATA[>y]]>", XmlTools.CData("x]]>y"));
        Assert.Equal("1.5", XmlTools.Escape(1.5));
    }

    [Fact]
    public async Task Templates_read_request_xml_and_request_soap()
    {
        await _client.CreateFlowAsync(Flow("Soap", "POST", "/orders.asmx", CatchAll(Status(),
            Body("{{ request.soap.version }}|{{ request.soap.operation }}|{{ request.soap.namespace }}|{{ request.soap.action }}|"
                + "{{ request.soap.body.Id }}|{{ request.soap.header.Auth.Token }}|{{ xml.list request.soap.body.Line | array.size }}|"
                + "{{ request.xml.Envelope.Body.GetOrder.Line[1]['@sku'] }}|{{ xml.text request.soap.body.Line[0] }}"))));

        var response = await PostXml("/orders.asmx", Envelope11, action: "urn:orders/GetOrder");
        Assert.Equal("1.1|GetOrder|urn:orders|urn:orders/GetOrder|42|abc|2|B2|Tea", await Text(response));
    }

    [Fact]
    public async Task Soap_helpers_write_envelopes_in_the_request_version()
    {
        await _client.CreateFlowAsync(Flow("Soap", "POST", "/calc", CatchAll(Status(),
            Body("""
                {{ capture inner }}<m:AddResponse xmlns:m="{{ request.soap.namespace }}"><m:Result>{{ (request.soap.body.a | string.to_int) + (request.soap.body.b | string.to_int) }}</m:Result></m:AddResponse>{{ end }}{{ soap.envelope inner }}
                """, "application/soap+xml"))));

        var request = """<e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope"><e:Body><c:Add xmlns:c="urn:calc"><c:a>2</c:a><c:b>3</c:b></c:Add></e:Body></e:Envelope>""";
        var response = await PostXml("/calc", request, "application/soap+xml");
        var document = XDocument.Parse(await Text(response));
        Assert.Equal(XmlTools.Soap12, document.Root!.Name.NamespaceName);
        Assert.Equal("5", document.Descendants(XName.Get("Result", "urn:calc")).Single().Value);
    }

    [Fact]
    public async Task Soap_fault_helper_and_xpath_helper_work_in_templates()
    {
        await _client.CreateFlowAsync(Flow("Fault", "POST", "/fault", CatchAll(Status("500"),
            Body("{{ soap.fault ('No order ' + (xml.xpath request.body '//GetOrder/Id')) 'client' '<code>404</code>' }}", "text/xml"))));

        var response = await PostXml("/fault", Envelope11);
        var text = await Text(response);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("<faultcode>soap:Client</faultcode>", text);
        Assert.Contains("<faultstring>No order 42</faultstring>", text);
        Assert.Contains("<detail><code>404</code></detail>", text);
    }

    [Fact]
    public async Task To_xml_and_parse_xml_are_global_like_their_json_twins()
    {
        await _client.CreateFlowAsync(Flow("Convert", "POST", "/convert", CatchAll(Status(),
            Body("{{ to_xml request.json 'Customer' false }}|{{ (parse_xml '<a><b>1</b></a>').a.b }}|{{ xml.pretty '<a><b/></a>' | string.replace '\\n' '' }}"))));

        var response = await _client.PostAsJsonAsync("/convert", new { name = "Ada & co", tags = new[] { "x", "y" } }, TestContext.Current.CancellationToken);
        Assert.Equal("<Customer><name>Ada &amp; co</name><tags>x</tags><tags>y</tags></Customer>|1|<a>  <b /></a>", await Text(response));
    }

    [Fact]
    public async Task Xml_and_soap_operation_conditions_pick_branches()
    {
        await _client.CreateFlowAsync(Flow("Pick", "POST", "/svc", Branch("Order 42", [Condition("xml", "//GetOrder/Id", "equals", "42")], Status(), Body("forty-two")),
            Branch("Cancel", [Condition("soapOperation", null, "equals", "CancelOrder")], Status(), Body("cancel")),
            Branch("Two lines", [Condition("xml", "count(//Line)", "equals", "2")], Status(), Body("two")),
            CatchAll(Status("404"))));

        Assert.Equal("forty-two", await Text(await PostXml("/svc", Envelope11)));
        Assert.Equal("cancel", await Text(await PostXml("/svc",
            """<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><CancelOrder><Id>1</Id></CancelOrder></s:Body></s:Envelope>""")));
        Assert.Equal("two", await Text(await PostXml("/svc", Envelope11.Replace("<o:Id>42</o:Id>", "<o:Id>7</o:Id>"))));
        Assert.Equal(HttpStatusCode.NotFound, (await PostXml("/svc", "not xml")).StatusCode);
    }

    [Fact]
    public async Task Broken_xpath_in_a_condition_is_refused_on_save()
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows", Flow("Bad", "POST", "/bad",
            Branch("x", [Condition("xml", "//[", "exists")], Status()), CatchAll(Status())), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("XPath", await Text(response));
    }

    private const string OrderXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:orders" xmlns="urn:orders" elementFormDefault="qualified">
          <xs:element name="GetOrder">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="Id" type="xs:int" />
                <xs:element name="Line" minOccurs="0" maxOccurs="unbounded">
                  <xs:complexType><xs:simpleContent><xs:extension base="xs:string"><xs:attribute name="sku" type="xs:string" /></xs:extension></xs:simpleContent></xs:complexType>
                </xs:element>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    [Fact]
    public async Task Validate_request_checks_soap_bodies_against_an_xsd_and_answers_a_fault()
    {
        await _client.CreateFlowAsync(Flow("Validated", "POST", "/validated", CatchAll(Status(),
            Step("validate-request", new { mode = "xmlSchema", xmlSchema = OrderXsd, failureFormat = "soapFault", onFailure = "stop", failureStatus = 500 }),
            Body("ok"))));

        Assert.Equal("ok", await Text(await PostXml("/validated", Envelope11)));

        var bad = await PostXml("/validated", Envelope11.Replace("<o:Id>42</o:Id>", "<o:Id>forty-two</o:Id>"));
        var text = await Text(bad);
        Assert.Equal(HttpStatusCode.InternalServerError, bad.StatusCode);
        Assert.Equal("text/xml", bad.Content.Headers.ContentType!.MediaType);
        Assert.Contains("<faultstring>Invalid request</faultstring>", text);
        Assert.Contains("GetOrder:", text);

        var broken = await PostXml("/validated", "<oops");
        Assert.Contains("Body is not valid XML", await Text(broken));
    }

    [Fact]
    public async Task Validate_request_refuses_a_broken_xsd_on_save()
    {
        var response = await _client.PostAsJsonAsync("/admin/api/flows/validate", Flow("Bad xsd", "POST", "/x",
            CatchAll(Status(), Step("validate-request", new { mode = "xmlSchema", xmlSchema = "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"a\" type=\"nope\" /></xs:schema>" }))),
            TestContext.Current.CancellationToken);
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!;
        Assert.False((bool)result["valid"]!);
        Assert.Contains("XML schema", result.ToJsonString());
    }

    [Fact]
    public async Task Response_and_previous_xml_are_parsed_for_later_steps()
    {
        await _client.CreateFlowAsync(Flow("Chain", "GET", "/chain", CatchAll(Status(),
            Body("<Order><Id>9</Id></Order>", "application/xml"),
            Step("set-cookie", new { cookies = new[] { new { action = "set", name = "order", value = "{{ previous.xml.Order.Id }}-{{ response.xml.Order.Id }}" } } }))));

        var response = await _client.GetAsync("/chain", TestContext.Current.CancellationToken);
        Assert.StartsWith("order=9-9", response.Headers.GetValues("Set-Cookie").Single());
    }

    [Fact]
    public async Task Template_helper_checks_xml_output()
    {
        var branch = CatchAll(Status(), Body("<a>", "text/xml"));
        var response = await _client.PostAsJsonAsync("/admin/api/templates/preview", new
        {
            flow = Flow("Helper", "POST", "/helper", branch), branch, processorIndex = 1, template = "<a>{{ 1 }}", contentType = "text/xml",
        }, TestContext.Current.CancellationToken);
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!;
        Assert.False((bool)result["check"]!["isXml"]!);
        Assert.NotNull(result["check"]!["xmlError"]);
    }
}
