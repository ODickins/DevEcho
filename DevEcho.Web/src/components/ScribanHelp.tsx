import { Button, Code, Flex, Popover, Table, Text } from '@radix-ui/themes'
import { QuestionMarkCircledIcon } from '@radix-ui/react-icons'

const VARIABLES: [string, string][] = [
  ['request.method', 'HTTP method, e.g. POST'],
  ['request.path', 'Path, e.g. /api/orders/42'],
  ['request.route.<name>', 'Values from {name} in the path template'],
  ['request.query.<name>', 'Query string value (array if repeated)'],
  ['request.headers["content-type"]', 'Request headers, lower-case names'],
  ['request.body', 'Raw body text'],
  ['request.json.<field>', 'Body parsed as JSON (null if not JSON)'],
  ['request.xml.<Root>.<Element>', 'Body parsed as XML, namespaces dropped; attributes are ["@name"]'],
  ['request.soap.body.<field>', 'The SOAP operation (also .operation, .namespace, .version, .action, .header)'],
  ['request.form.<field>', 'Form fields for form posts'],
  ['response.status_code', 'Current status (also headers, body)'],
  ['previous.body', 'Output of the processor before this one'],
  ['previous.json.<field>', 'That output parsed as JSON'],
  ['steps[0].status_code', 'Outputs of all earlier processors'],
  ['vars.<name>', 'Values shared between processors'],
  ['flow.name / branch.name', 'Matched flow and branch'],
  ['guid', 'A new random GUID'],
  ['to_json <value>', 'Serializes a value as JSON'],
  ['parse_json <text>', 'Parses JSON text into an object'],
  ['<value> | remove_whitespace', 'Takes out every space, tab and line break'],
  ['<value> | trim', 'Takes whitespace off both ends'],
  ['<value> | xml.escape', 'Escapes text for XML (also xml.xpath, xml.list, to_xml, parse_xml)'],
  ['soap.envelope <xml>', 'Wraps XML in an Envelope matching the request (also soap.fault)'],
  ['date.now', 'Current time (plus all Scriban built-ins)'],
]

export function ScribanHelp() {
  return (
    <Popover.Root>
      <Popover.Trigger>
        <Button variant="ghost" color="gray">
          <QuestionMarkCircledIcon /> Template help
        </Button>
      </Popover.Trigger>
      <Popover.Content width="520px">
        <Flex direction="column" gap="2">
          <Text size="2">
            Templates use <a href="https://github.com/scriban/scriban/tree/master/doc" target="_blank" rel="noreferrer">Scriban</a>.
            For example <Code>{'{{ request.json.id }}'}</Code>.
          </Text>
          <Table.Root size="1">
            <Table.Body>
              {VARIABLES.map(([name, description]) => (
                <Table.Row key={name}>
                  <Table.Cell><Code size="1">{name}</Code></Table.Cell>
                  <Table.Cell><Text size="1">{description}</Text></Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Root>
        </Flex>
      </Popover.Content>
    </Popover.Root>
  )
}
